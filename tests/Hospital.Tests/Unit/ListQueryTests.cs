using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;

namespace Hospital.Tests.Unit;

/// <summary>
/// The twelve screens this node caught up on, and what each of their queries
/// actually answers.
/// </summary>
/// <remarks>
/// <para>
/// THE SWEEP IN <c>ScreenTests</c> IS NOT ENOUGH FOR THESE. It proves every
/// statement compiles and runs, which catches a renamed column; it cannot catch
/// a statement that runs perfectly and answers the wrong question. A bed board
/// that names nobody, an alerts page showing another department's alerts, an
/// outbox showing the whole branch's post, a partner tally with one row per
/// referral instead of one per hospital — every one of those is a green sweep
/// and a wrong screen.
/// </para>
/// <para>
/// So each of these seeds the records, opens the screen, and reads the row.
/// </para>
/// </remarks>
public static class ListQueryTests
{
    private const string Ts = "2026-12-16T08:00:00Z";

    public static void Register(TestRegistry tests)
    {
        /*
         * ONE ROW PER HOSPITAL, NOT PER REFERRAL. This is the only screen on the
         * node that groups, and the grouping is the whole screen: without it a
         * facility taking a hundred patients a year is a hundred rows and the
         * tally the screen exists to show cannot be read at all.
         */
        tests.Add("screens", "the partner tally is one row per facility, counted both ways", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await ReferralAsync(fixture, "r1", "Mulago National", "out");
            await ReferralAsync(fixture, "r2", "Mulago National", "out");
            await ReferralAsync(fixture, "r3", "Mulago National", "in");
            await ReferralAsync(fixture, "r4", "Nsambya Hospital", "out");

            var view = await service.ListAsync(
                new ListQuery { Screen = "referral-partners", Size = 50 },
                Caller.System);

            Assert.Equal(2, view.Rows.Count);

            // THE TOTAL IS THE NUMBER OF FACILITIES. A count that answered four
            // would page this screen as though it had four rows.
            Assert.Equal(2L, view.Total);

            var mulago = Row(view, "facility_name", "Mulago National");

            Assert.Equal(2L, Number(mulago, "sent"));
            Assert.Equal(1L, Number(mulago, "received"));
            Assert.Equal(3L, Number(mulago, "total"));

            var nsambya = Row(view, "facility_name", "Nsambya Hospital");

            Assert.Equal(1L, Number(nsambya, "sent"));
            Assert.Equal(0L, Number(nsambya, "received"));
        });

        /*
         * THE OCCUPANT IS TWO HOPS AWAY. A bed board whose "who is in it" column
         * is empty reads as an empty hospital, and the nurse who believes it puts
         * a second patient in an occupied bed.
         */
        tests.Add("screens", "the bed board names the patient in the bed, and nobody in a free one", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await fixture.SeedAsync("hms_wards", "w1", 1, Ts, ("code", "MW"), ("name", "Maternity"));
            await fixture.SeedAsync("hms_beds", "b1", 1, Ts, ("ward_id", "w1"), ("bed_no", "A1"), ("status", "occupied"));
            await fixture.SeedAsync("hms_beds", "b2", 1, Ts, ("ward_id", "w1"), ("bed_no", "A2"), ("status", "free"));

            await fixture.SeedAsync(
                "hms_patients", "p1", 1, Ts, ("patient_no", "P-1"), ("full_name", "Aceng Grace"));

            await fixture.SeedAsync(
                "hms_admissions", "a1", 1, Ts,
                ("admission_no", "ADM-1"), ("visit_id", "v1"), ("patient_id", "p1"),
                ("ward_id", "w1"), ("bed_id", "b1"), ("admitted_at", Ts));

            await fixture.SeedAsync(
                "hms_bed_assignments", "ba1", 1, Ts,
                ("admission_id", "a1"), ("bed_id", "b1"), ("ward_id", "w1"),
                ("bed_label", "A1"), ("from_at", Ts), ("to_at", null));

            var view = await service.ListAsync(
                new ListQuery { Screen = "beds", Size = 50 },
                Caller.System);

            var occupied = Row(view, "bed_no", "A1");

            Assert.Equal("Maternity", Text(occupied, "ward_name"));
            Assert.Equal("Aceng Grace", Text(occupied, "patient_name"));

            // An empty bed is a row with nobody on it, not a missing row.
            var free = Row(view, "bed_no", "A2");

            Assert.Equal("Maternity", Text(free, "ward_name"));
            Assert.Null(Text(free, "patient_name"));
        });

        /*
         * A BED WHOSE OCCUPANT HAS GONE HOME IS FREE. The assignment is closed
         * rather than deleted, so the subquery has to read `to_at` — without it
         * the board would name every patient the bed has ever held.
         */
        tests.Add("screens", "a discharged patient is off the bed board", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await fixture.SeedAsync("hms_wards", "w1", 1, Ts, ("code", "MW"), ("name", "Maternity"));
            await fixture.SeedAsync("hms_beds", "b1", 1, Ts, ("ward_id", "w1"), ("bed_no", "A1"), ("status", "free"));

            await fixture.SeedAsync(
                "hms_patients", "p1", 1, Ts, ("patient_no", "P-1"), ("full_name", "Aceng Grace"));

            await fixture.SeedAsync(
                "hms_admissions", "a1", 1, Ts,
                ("admission_no", "ADM-1"), ("visit_id", "v1"), ("patient_id", "p1"),
                ("ward_id", "w1"), ("bed_id", "b1"), ("admitted_at", Ts));

            await fixture.SeedAsync(
                "hms_bed_assignments", "ba1", 1, Ts,
                ("admission_id", "a1"), ("bed_id", "b1"), ("ward_id", "w1"),
                ("bed_label", "A1"), ("from_at", Ts), ("to_at", "2026-12-16T18:00:00Z"));

            var view = await service.ListAsync(
                new ListQuery { Screen = "beds", Size = 50 },
                Caller.System);

            Assert.Null(Text(Row(view, "bed_no", "A1"), "patient_name"));
        });

        /*
         * THE DUPLICATE SCREEN READS THE OTHER WAY ROUND FROM THE CLOUD'S, and
         * this is where that is pinned. The cloud scores a candidate a clerk is
         * typing; this lists the collisions already in the register. Both answer
         * "these two look like one person", and the desk needs to know WHICH of
         * the two things matched before it merges anything.
         */
        tests.Add("screens", "the duplicate screen finds a collision and says what matched", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            // Same phone, different spelling of the name.
            await PatientAsync(fixture, "p1", "P-1", "Okello John", "0772000111");
            await PatientAsync(fixture, "p2", "P-2", "Okello Jon", "0772000111");

            // Same name, no phone on either.
            await PatientAsync(fixture, "p3", "P-3", "Nakato Sarah", null);
            await PatientAsync(fixture, "p4", "P-4", " nakato sarah ", null);

            // Nobody else's.
            await PatientAsync(fixture, "p5", "P-5", "Byaruhanga Peter", "0700999888");

            var view = await service.ListAsync(
                new ListQuery { Screen = "duplicates", Size = 50 },
                Caller.System);

            var listed = view.Rows.Select(r => Text(r, "patient_no")).ToHashSet(StringComparer.Ordinal);

            Assert.True(
                listed.SetEquals(new[] { "P-1", "P-2", "P-3", "P-4" }),
                "the duplicate screen listed: " + string.Join(", ", listed.Order(StringComparer.Ordinal)));

            Assert.Equal("Phone", Text(Row(view, "patient_no", "P-1"), "matched_on"));
            Assert.Equal("Name", Text(Row(view, "patient_no", "P-3"), "matched_on"));
        });

        tests.Add("screens", "two records that are the same name AND the same phone say so", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await PatientAsync(fixture, "p1", "P-1", "Okello John", "0772000111");
            await PatientAsync(fixture, "p2", "P-2", "OKELLO JOHN", "0772000111");

            var view = await service.ListAsync(
                new ListQuery { Screen = "duplicates", Size = 50 },
                Caller.System);

            Assert.Equal("Name and phone", Text(Row(view, "patient_no", "P-1"), "matched_on"));
        });

        /*
         * A PATIENT ALREADY MERGED IS NOT A DUPLICATE ANY MORE. Leaving them in
         * would mean the screen can never be emptied: every merge a desk does
         * leaves the pair on it for ever and the clerk stops trusting the list.
         */
        tests.Add("screens", "a record already merged away is off the duplicate screen", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await PatientAsync(fixture, "p1", "P-1", "Okello John", "0772000111");
            await fixture.SeedAsync(
                "hms_patients", "p2", 1, Ts,
                ("patient_no", "P-2"), ("full_name", "Okello John"),
                ("phone", "0772000111"), ("merged_into_id", "p1"));

            var view = await service.ListAsync(
                new ListQuery { Screen = "duplicates", Size = 50 },
                Caller.System);

            Assert.Equal(0, view.Rows.Count);
        });

        /*
         * AN ALERT RAISED FOR A ROLE REACHES THAT ROLE AND NOBODY ELSE. Both
         * halves matter: the node binds one `:user`, so the role half is an
         * EXISTS against the roles table, and getting it wrong in either
         * direction is silent — a cashier who never sees a low-float alert, or
         * a cleaner reading the ward's clinical notices.
         */
        tests.Add("screens", "an alert for a role reaches that role, and not another", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await fixture.SeedAsync("hms_user_roles", "ur1", 1, Ts, ("user_id", Cashier.UserId), ("role", "cashier"));
            await fixture.SeedAsync("hms_user_roles", "ur2", 1, Ts, ("user_id", Nurse.UserId), ("role", "nurse"));

            await NotificationAsync(fixture, "n1", title: "Till float is low", role: "cashier", user: null);
            await NotificationAsync(fixture, "n2", title: "Ward round due", role: "nurse", user: null);
            await NotificationAsync(fixture, "n3", title: "Your leave was granted", role: null, user: Cashier.UserId);

            var mine = await service.ListAsync(new ListQuery { Screen = "notifications", Size = 50 }, Cashier);

            var titles = mine.Rows.Select(r => Text(r, "title")).ToHashSet(StringComparer.Ordinal);

            Assert.True(
                titles.SetEquals(new[] { "Till float is low", "Your leave was granted" }),
                "the cashier was shown: " + string.Join(" | ", titles.Order(StringComparer.Ordinal)));

            var theirs = await service.ListAsync(new ListQuery { Screen = "notifications", Size = 50 }, Nurse);

            Assert.Equal(1, theirs.Rows.Count);
            Assert.Equal("Ward round due", Text(theirs.Rows[0], "title"));
        });

        tests.Add("screens", "an alert that has been read is off the alerts screen", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await fixture.SeedAsync("hms_user_roles", "ur1", 1, Ts, ("user_id", Cashier.UserId), ("role", "cashier"));
            await NotificationAsync(fixture, "n1", title: "Till float is low", role: "cashier", user: null);

            await fixture.Database.ExecuteAsync(
                "UPDATE hms_notifications SET read_at = :now WHERE id = 'n1'",
                new Dictionary<string, object?> { ["now"] = Ts });

            var view = await service.ListAsync(new ListQuery { Screen = "notifications", Size = 50 }, Cashier);

            Assert.Equal(0, view.Rows.Count);
        });

        /*
         * "SENT" MEANS WHAT I SENT. The inbox side of this pair is branch-wide
         * already; an outbox that was would put every clerk's post in front of
         * everyone, which on a hospital's internal messages is a disclosure and
         * not an inconvenience.
         */
        tests.Add("screens", "the outbox carries only what this person sent", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await MessageAsync(fixture, "m1", Cashier.UserId!, "Float handed over");
            await MessageAsync(fixture, "m2", Nurse.UserId!, "Ward keys");

            var view = await service.ListAsync(new ListQuery { Screen = "outbox", Size = 50 }, Cashier);

            Assert.Equal(1, view.Rows.Count);
            Assert.Equal("Float handed over", Text(view.Rows[0], "subject"));
            Assert.Equal(1L, view.Total);
        });

        /*
         * EACH OF THE REMAINING FILTERS IS THE ONE ITS OWN LABEL PROMISES. A
         * screen called "Tills that have been closed" listing an open till, or
         * "SMS waiting to go" listing one already sent, is a screen somebody acts
         * on wrongly — and nothing but a seeded row either way can show it.
         */
        tests.Add("screens", "a screen that promises a filter applies it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await UserAsync(fixture, "u1", "cashier1", "Atim Mary");

            await fixture.SeedAsync(
                "hms_shifts", "s1", 1, Ts,
                ("user_id", "u1"), ("shift_type", "day"), ("business_date", "2026-12-15"),
                ("opened_at", Ts), ("closed_at", "2026-12-15T18:00:00Z"), ("difference", -500L));

            await fixture.SeedAsync(
                "hms_shifts", "s2", 1, Ts,
                ("user_id", "u1"), ("shift_type", "day"), ("business_date", "2026-12-16"),
                ("opened_at", Ts), ("closed_at", null));

            var shifts = await service.ListAsync(new ListQuery { Screen = "shifts", Size = 50 }, Caller.System);

            Assert.Equal(1, shifts.Rows.Count);
            Assert.Equal("Atim Mary", Text(shifts.Rows[0], "user_name"));
            Assert.Equal(-500L, Number(shifts.Rows[0], "difference"));

            await fixture.SeedAsync(
                "hms_sms_messages", "sms1", 1, Ts,
                ("to_phone", "0772000111"), ("body", "Your results are ready"),
                ("queued_at", Ts), ("status", "queued"));

            await fixture.SeedAsync(
                "hms_sms_messages", "sms2", 1, Ts,
                ("to_phone", "0772000222"), ("body", "Appointment tomorrow"),
                ("queued_at", Ts), ("status", "sent"));

            var sms = await service.ListAsync(new ListQuery { Screen = "sms-due", Size = 50 }, Caller.System);

            Assert.Equal(1, sms.Rows.Count);
            Assert.Equal("0772000111", Text(sms.Rows[0], "to_phone"));

            await fixture.SeedAsync(
                "hms_assets", "as1", 1, Ts,
                ("asset_no", "AS-1"), ("name", "Autoclave"), ("next_service_on", "2027-01-05"));

            await fixture.SeedAsync(
                "hms_assets", "as2", 1, Ts,
                ("asset_no", "AS-2"), ("name", "Wheelchair"), ("next_service_on", null));

            var due = await service.ListAsync(new ListQuery { Screen = "assets-due", Size = 50 }, Caller.System);

            Assert.Equal(1, due.Rows.Count);
            Assert.Equal("Autoclave", Text(due.Rows[0], "name"));
        });

        /*
         * THE FOUR THAT ONLY NEEDED A NAME BESIDE AN ID. Each of these reads a
         * staff member or a patient through one hop, and a row showing a bare
         * UUID where a name belongs is the whole defect this test exists for.
         */
        tests.Add("screens", "a rota line, a leave request and a package carry a person's name", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await UserAsync(fixture, "u1", "nurse1", "Akello Betty");

            await fixture.SeedAsync(
                "hms_staff_schedules", "sc1", 1, Ts,
                ("user_id", "u1"), ("weekday", 1L), ("starts_at", "08:00"), ("ends_at", "17:00"),
                ("department", "Maternity"), ("schedule_type", "shift"));

            var rota = await service.ListAsync(new ListQuery { Screen = "rota", Size = 50 }, Caller.System);

            Assert.Equal(1, rota.Rows.Count);
            Assert.Equal("Akello Betty", Text(rota.Rows[0], "staff_name"));
            Assert.Equal("Maternity", Text(rota.Rows[0], "department"));

            await fixture.SeedAsync(
                "hms_leave_requests", "lv1", 1, Ts,
                ("user_id", "u1"), ("leave_type", "annual"),
                ("from_date", "2027-01-02"), ("to_date", "2027-01-09"), ("status", "pending"));

            var leave = await service.ListAsync(new ListQuery { Screen = "leave", Size = 50 }, Caller.System);

            Assert.Equal(1, leave.Rows.Count);
            Assert.Equal("Akello Betty", Text(leave.Rows[0], "staff_name"));

            await PatientAsync(fixture, "p1", "P-1", "Aceng Grace", null);

            await fixture.SeedAsync(
                "hms_patient_packages", "pp1", 1, Ts,
                ("patient_id", "p1"), ("package_id", "pk1"), ("package_name", "Maternity package"),
                ("purchased_at", Ts), ("expires_on", "2027-06-30"), ("status", "active"));

            var held = await service.ListAsync(new ListQuery { Screen = "packages-held", Size = 50 }, Caller.System);

            Assert.Equal(1, held.Rows.Count);
            Assert.Equal("Aceng Grace", Text(held.Rows[0], "patient_name"));
            Assert.Equal("Maternity package", Text(held.Rows[0], "package_name"));
        });

        /*
         * THE PACKAGE RECORD'S TWO PANELS ARE DIFFERENT ANSWERS, and both have to
         * be the true one. What has been USED is a table on this branch. What is
         * STILL COVERED is the package's allowance minus that usage, which the
         * cloud assembles — so it says so, rather than showing an empty box that
         * reads as "nothing is covered".
         */
        tests.Add("screens", "a package shows what was used here, and says where the balance is worked out", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            await PatientAsync(fixture, "p1", "P-1", "Aceng Grace", null);

            await fixture.SeedAsync(
                "hms_patient_packages", "pp1", 1, Ts,
                ("patient_id", "p1"), ("package_id", "pk1"), ("package_name", "Maternity package"),
                ("purchased_at", Ts), ("expires_on", "2027-06-30"), ("status", "active"));

            await fixture.SeedAsync(
                "hms_patient_package_usage", "u1", 1, Ts,
                ("patient_package_id", "pp1"), ("item_type", "service"), ("item_id", "sv1"),
                ("description", "Antenatal review"), ("quantity", 1L), ("used_at", Ts));

            var view = await service.DetailAsync(
                new DetailQuery { Screen = "packages-held", Id = "pp1" },
                Caller.System);

            var used = view.Panels.Single(p => string.Equals(p.Id, "usage", StringComparison.Ordinal));

            Assert.Equal(1, used.Rows.Count);
            Assert.Equal("Antenatal review", Text(used.Rows[0], "description"));

            var remaining = view.Panels.Single(p => string.Equals(p.Id, "remaining", StringComparison.Ordinal));

            Assert.Equal(0, remaining.Rows.Count);
            Assert.Contains(remaining.Empty ?? "", "cloud");
        });

        /*
         * EVERY RECORD THAT OPENS CAN BE READ, INCLUDING THE TWO WITH NO LIST IN
         * FRONT OF THEM. A gate pass and a receipt are printed from an id, so
         * nothing in the sidebar leads to them and the sweep over list screens
         * never touches them — which is how both came to answer "a screen this
         * node cannot read" while every test passed.
         */
        tests.Add("screens", "every kind of record that opens can be read, listed or not", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var broken = new List<string>();

            // THE ONE THAT IS NOT A RECORD AT ALL. `/reports/{name}` opens a
            // report RUN — figures worked out across many tables at the moment
            // it is asked for — and this node has no report engine, so there is
            // nothing for a query spec to point at. Named here so that a second
            // one appearing is a failure rather than a quiet gap.
            var notRecords = new HashSet<string>(StringComparer.Ordinal) { "reports" };

            foreach (var slug in notRecords)
            {
                Assert.True(
                    DeclarationLoader.Current.Details.ContainsKey(slug),
                    $"'{slug}' is no longer a kind of record, so this test is excusing nothing.");
            }

            foreach (var slug in DeclarationLoader.Current.Details.Keys.Except(notRecords))
            {
                try
                {
                    // An id this branch does not hold: the point is that the
                    // statement RUNS and says there is no such record, not that
                    // a record comes back.
                    await service.DetailAsync(
                        new DetailQuery { Screen = slug, Id = "00000000-0000-4000-8000-000000000000" },
                        Caller.System);
                }
                catch (KeyNotFoundException missing)
                    when (missing.Message.Contains("with that id", StringComparison.Ordinal))
                {
                    // The record is simply not here, which is the answer wanted.
                }
                catch (Exception failure)
                {
                    broken.Add($"{slug}: {failure.Message}");
                }
            }

            Assert.True(
                broken.Count == 0,
                "these kinds of record could not be opened:\n      " + string.Join("\n      ", broken));
        });

        /*
         * A MERGE IS REFUSED BY NAME. The duplicate screen is the point of the
         * catch-up and the action that screen offers is the one this node must
         * not carry out — so the refusal has to be a sentence the console can
         * show, not a missing button.
         */
        tests.Add("screens", "a patient merge is refused here, with the reason the console can show", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var planner = await PlannerAsync(fixture);

            Assert.False(
                planner.Supports("patient.merge", out var why),
                "this node planned a patient merge, which writes across dozens of tables.");

            Assert.NotNull(why);
            Assert.Contains(why!, "cloud");
        });
    }

    private static readonly Caller Cashier = new()
    {
        UserId = "11111111-1111-4111-8111-111111111111",
        Username = "cashier1",
        Roles = ["cashier"],
    };

    private static readonly Caller Nurse = new()
    {
        UserId = "22222222-2222-4222-8222-222222222222",
        Username = "nurse1",
        Roles = ["nurse"],
    };

    private static Task ReferralAsync(Fixture fixture, string id, string facility, string direction) =>
        fixture.SeedAsync(
            "hms_referrals", id, 1, Ts,
            ("referral_no", "REF-" + id), ("patient_id", "p1"), ("facility_name", facility),
            ("direction", direction), ("referred_at", Ts), ("reason", "Specialist review"));

    /// <summary>
    /// A staff row, which three of these screens read a name out of.
    /// </summary>
    /// <remarks>
    /// `password_hash` is NOT NULL on this table and the placeholder is the
    /// shortest thing that is plainly not a hash: this node never stores a real
    /// one, and a fixture that looked like it did would be read as proof that it
    /// can.
    /// </remarks>
    private static Task UserAsync(Fixture fixture, string id, string username, string name) =>
        fixture.SeedAsync(
            "hms_users", id, 1, Ts,
            ("username", username), ("full_name", name), ("password_hash", "not-a-hash"));

    private static Task PatientAsync(Fixture fixture, string id, string number, string name, string? phone) =>
        fixture.SeedAsync(
            "hms_patients", id, 1, Ts,
            ("patient_no", number), ("full_name", name), ("phone", phone));

    private static Task NotificationAsync(Fixture fixture, string id, string title, string? role, string? user) =>
        fixture.SeedAsync(
            "hms_notifications", id, 1, Ts,
            ("kind", "info"), ("title", title), ("body", title),
            ("audience_role", role), ("audience_user_id", user));

    private static Task MessageAsync(Fixture fixture, string id, string from, string subject) =>
        fixture.SeedAsync(
            "hms_messages", id, 1, Ts,
            ("from_user_id", from), ("from_name", "someone"),
            ("subject", subject), ("body", subject), ("sent_at", Ts));

    private static IReadOnlyDictionary<string, object?> Row(ListView view, string column, string value) =>
        view.Rows.SingleOrDefault(r => string.Equals(Text(r, column), value, StringComparison.Ordinal))
        ?? throw new InvalidOperationException(
            $"no row on '{view.Screen}' has {column} = '{value}'. It carried: "
            + string.Join(" | ", view.Rows.Select(r => Text(r, column) ?? "<null>")));

    private static string? Text(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;

    private static long? Number(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var value) && value is not null
            ? Convert.ToInt64(value, CultureInfo.InvariantCulture)
            : null;

    private static async Task<ActionPlanner> PlannerAsync(Fixture fixture) =>
        new(DeclarationLoader.Current, await SchemaCatalogue.ReadAsync(fixture.Database));

    private static async Task<ScreenService> ServiceAsync(Fixture fixture)
    {
        var schema = await SchemaCatalogue.ReadAsync(fixture.Database);
        var planner = new ActionPlanner(DeclarationLoader.Current, schema);

        return new ScreenService(
            fixture.Database,
            fixture.Permits,
            planner,
            new ScreenWriter(
                fixture.Database,
                fixture.Work,
                fixture.Audit,
                planner,
                new NumberSequence(fixture.Database, fixture.Clock),
                fixture.BranchId,
                fixture.BranchCode),
            schema,
            fixture.BranchId);
    }
}
