using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;
using Hospital.Screens.Domain;

namespace Hospital.Tests.Unit;

/// <summary>
/// The screens of figures — the dashboard, the till, today's sales, the queues,
/// morbidity and the rest — which used to answer "has no query spec".
/// </summary>
/// <remarks>
/// THE CLOCK IS KAMPALA'S. Every stamp is stored in UTC and the hospital's day
/// is three hours ahead of it, so a payment taken at one in the morning is
/// stored on the previous UTC date. Each test runs at 10:00 local on
/// 22 December 2026, and the money tests seed both sides of that edge.
/// </remarks>
public static class FactsTests
{
    private const string Ts = "2026-12-22 06:00:00";

    private static readonly Caller Admin = new() { UserId = "u-admin", Username = "admin", Roles = [Role.Admin] };

    private static readonly Caller Cashier = new() { UserId = "u-cash", Username = "cash", Roles = [Role.Cashier] };

    public static void Register(TestRegistry tests)
    {
        tests.Add("facts", "every screen of figures answers against the real schema", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            var figures = DeclarationLoader.Current.Screens.Values
                .Where(s => !string.Equals(s.Kind, "list", StringComparison.Ordinal))
                .ToList();

            Assert.True(figures.Count >= 12, $"expected the twelve screens of figures; found {figures.Count}.");

            var broken = new List<string>();

            foreach (var screen in figures)
            {
                try
                {
                    var view = await service.ListAsync(new ListQuery { Screen = screen.Id }, Caller.System);

                    Assert.Equal(screen.Kind, view.Kind);
                    Assert.True(view.Facts is not null, $"{screen.Id} answered no figures.");
                }
                catch (Exception failure)
                {
                    broken.Add($"{screen.Id}: {failure.Message}");
                }
            }

            Assert.True(broken.Count == 0, "screens that do not answer:\n  " + string.Join("\n  ", broken));
        });

        tests.Add("facts", "the dashboard counts today's money on the hospital's day and splits it by category", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            await BillAsync(fixture, "b1", ("service", 6000), ("medicine", 4000));
            await BillAsync(fixture, "b2", ("lab_test", 3000));

            // 09:00 local today, 01:00 local today (the UTC date before), and
            // 23:00 local YESTERDAY — the last must not count.
            await PaymentAsync(fixture, "p1", "b1", 10000, "2026-12-22 06:00:00");
            await PaymentAsync(fixture, "p2", "b2", 3000, "2026-12-21 22:00:00");
            await PaymentAsync(fixture, "p3", "b2", 500, "2026-12-21 20:00:00");

            await VisitAsync(fixture, "v1", "waiting_doctor", "2026-12-22 05:00:00");
            await VisitAsync(fixture, "v2", "closed", "2026-12-20 05:00:00");

            var view = await service.ListAsync(new ListQuery { Screen = "dashboard" }, Admin);
            var facts = view.Facts!;
            var today = (IReadOnlyDictionary<string, object?>)facts["today"]!;
            var split = (IReadOnlyDictionary<string, object?>)today["byCategory"]!;

            Assert.Equal("dashboard", view.Kind);
            Assert.Equal("2026-12-22", facts["date"]);
            Assert.Equal(13000L, today["total"]);
            Assert.Equal(2L, today["payments"]);
            Assert.Equal(6000L, split["service"]);
            Assert.Equal(4000L, split["medicine"]);
            Assert.Equal(3000L, split["lab_test"]);

            // A visit opened today is a patient seen today; the closed one from
            // Sunday is not.
            Assert.Equal(1L, facts["patientsSeen"]);

            var queues = (IReadOnlyDictionary<string, object?>)facts["queues"]!;
            Assert.Equal(1L, queues["waiting_doctor"]);
            Assert.Equal(1L, queues["closed"]);
            Assert.Equal("date", string.Join(",", view.Period));
            Assert.Equal("2026-12-22", view.Args["date"]);
        });

        tests.Add("facts", "a cashier's dashboard is her own takings and nothing branch-wide", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            await BillAsync(fixture, "b1", ("service", 5000));
            await PaymentAsync(fixture, "p1", "b1", 2000, Ts, receivedBy: Cashier.UserId);
            await PaymentAsync(fixture, "p2", "b1", 3000, Ts, receivedBy: "someone-else");

            var facts = (await service.ListAsync(new ListQuery { Screen = "dashboard" }, Cashier)).Facts!;
            var today = (IReadOnlyDictionary<string, object?>)facts["today"]!;

            Assert.Equal(2000L, today["total"]);
            Assert.False(facts.ContainsKey("month"), "a cashier saw the month's figures.");
            Assert.False(facts.ContainsKey("queues"), "a cashier saw the branch's queues.");
        });

        tests.Add("facts", "the queues screen counts every status and each figure opens its queue", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            await VisitAsync(fixture, "v1", "waiting_triage", Ts);
            await VisitAsync(fixture, "v2", "waiting_triage", Ts);

            var view = await service.ListAsync(new ListQuery { Screen = "queues" }, Admin);

            Assert.Equal(10, view.Facts!.Count);
            Assert.Equal(2L, view.Facts["waiting_triage"]);
            Assert.Equal(0L, view.Facts["registered"]);
            Assert.Equal("queue:waiting_triage", view.Links["waiting_triage"]);
        });

        tests.Add("facts", "my till is empty with no till open, and reconciles one that is", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            var none = await service.ListAsync(new ListQuery { Screen = "till" }, Cashier);
            Assert.Equal("No till is open for you.", none.Facts!["till"]);

            await fixture.SeedAsync(
                "hms_shifts", "s1", 1, Ts,
                ("user_id", Cashier.UserId), ("shift_type", "day"), ("business_date", "2026-12-22"),
                ("opened_at", "2026-12-22 05:00:00"), ("opening_float", 10000));
            await BillAsync(fixture, "b1", ("service", 5000));
            await PaymentAsync(fixture, "p1", "b1", 5000, Ts, shiftId: "s1");

            var till = (await service.ListAsync(new ListQuery { Screen = "till" }, Cashier)).Facts!;
            var reconciliation = (IReadOnlyDictionary<string, object?>)till["reconciliation"]!;

            Assert.Equal(15000L, reconciliation["expected"]);
            Assert.Equal("2026-12-22 20:00", till["mustCloseBy"]);
            Assert.Equal(false, till["isOverdue"]);
            Assert.Equal(600L, till["minutesLeft"]);
        });

        tests.Add("facts", "morbidity counts cases by chapter and leaves ruled-out diagnoses out", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            await VisitAsync(fixture, "v1", "closed", Ts, patient: "pa");
            await VisitAsync(fixture, "v2", "closed", Ts, patient: "pb");
            await DiagnosisAsync(fixture, "d1", "v1", "pa", "B54", "I", "confirmed");
            await DiagnosisAsync(fixture, "d2", "v2", "pb", "B54", "I", "provisional");
            await DiagnosisAsync(fixture, "d3", "v2", "pb", "J06.9", "X", "ruled_out");

            var view = await service.ListAsync(
                new ListQuery { Screen = "morbidity", From = "2026-12-01", To = "2026-12-22" },
                Admin);

            Assert.Equal(2L, view.Facts!["total_cases"]);

            var chapters = (IReadOnlyList<object?>)view.Facts["chapters"]!;
            var first = (IReadOnlyDictionary<string, object?>)chapters.Single()!;
            var code = (IReadOnlyDictionary<string, object?>)((IReadOnlyList<object?>)first["codes"]!).Single()!;

            Assert.Equal("I", first["chapter"]);
            Assert.Equal(2L, code["patients"]);
        });

        tests.Add("facts", "a date that is not YYYY-MM-DD is refused on its field", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);

            var refused = await Assert.ThrowsAsync<ScreenValidationException>(
                () => service.ListAsync(new ListQuery { Screen = "dashboard", Date = "22/12/2026" }, Admin));

            Assert.Equal("Write the date as YYYY-MM-DD.", refused.Errors["date"]);
        });

        tests.Add("facts", "a screen of figures keeps its module gate", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture);
            var nurse = new Caller { UserId = "u-n", Username = "nurse", Roles = [Role.Nurse] };

            await Assert.ThrowsAsync<Exception>(
                () => service.ListAsync(new ListQuery { Screen = "dashboard" }, nurse));
        });
    }

    private static Task BillAsync(Fixture fixture, string id, params (string Type, long Amount)[] lines)
    {
        var seeded = fixture.SeedAsync("hms_bills", id, 1, Ts, ("bill_no", "BILL-" + id), ("status", "open"));
        var line = 0;

        return seeded.ContinueWith(_ => Task.WhenAll(lines.Select(item => fixture.SeedAsync(
            "hms_bill_items", id + "-" + (++line), 1, Ts,
            ("bill_id", id), ("item_type", item.Type), ("description", item.Type),
            ("quantity", 1), ("unit_price", item.Amount), ("line_total", item.Amount), ("line_no", line))))).Unwrap();
    }

    private static Task PaymentAsync(
        Fixture fixture,
        string id,
        string bill,
        long amount,
        string paidAt,
        string? receivedBy = null,
        string? shiftId = null) =>
        fixture.SeedAsync(
            "hms_payments", id, 1, paidAt,
            ("receipt_no", "R-" + id), ("bill_id", bill), ("amount", amount), ("method", "cash"),
            ("paid_at", paidAt), ("received_by", receivedBy), ("shift_id", shiftId));

    private static Task VisitAsync(Fixture fixture, string id, string status, string createdAt, string patient = "p1") =>
        fixture.SeedAsync(
            "hms_visits", id, 1, createdAt,
            ("visit_no", "V-" + id), ("patient_id", patient), ("type", "outpatient"), ("status", status));

    private static Task DiagnosisAsync(
        Fixture fixture,
        string id,
        string visit,
        string patient,
        string code,
        string chapter,
        string certainty) =>
        fixture.SeedAsync(
            "hms_diagnoses", id, 1, Ts,
            ("visit_id", visit), ("patient_id", patient), ("icd10_code", code), ("icd10_title", code),
            ("icd10_chapter", chapter), ("diagnosis_type", "primary"), ("certainty", certainty));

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
            fixture.BranchId,
            new FactsReader(fixture.Database, fixture.BranchId, new KampalaMorning()));
    }

    /// <summary>10:00 on 22 December 2026, in a fixed UTC+3 zone.</summary>
    private sealed class KampalaMorning : TimeProvider
    {
        private static readonly TimeZoneInfo Zone =
            TimeZoneInfo.CreateCustomTimeZone("Test/Kampala", TimeSpan.FromHours(3), "Kampala", "Kampala");

        public override DateTimeOffset GetUtcNow() => new(2026, 12, 22, 7, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => Zone;
    }
}
