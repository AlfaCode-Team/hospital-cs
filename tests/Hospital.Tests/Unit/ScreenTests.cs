using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;
using Hospital.Screens.Domain;

namespace Hospital.Tests.Unit;

/// <summary>
/// The console's one hundred screens, and the two hundred and fifty actions
/// behind them.
/// </summary>
/// <remarks>
/// <para>
/// THE FIRST TEST HERE IS THE ONE THAT MATTERS. It runs every list screen's
/// query against a real database with the real schema. Eighty-eight queries
/// assembled from a JSON file cannot be reviewed by reading them; the only
/// honest check is to execute each one and see that SQLite accepts it. A column
/// renamed by a cloud migration, a join to a table that is not here, an
/// expression with a typo — all of them are a failing test here and a 500 at a
/// reception desk otherwise.
/// </para>
/// </remarks>
public static class ScreenTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("screens", "every module assembly embeds the manifest the boot reads", () =>
        {
            // THIS TEST EXISTS BECAUSE THE SUITE WAS GREEN AND THE NODE WOULD
            // NOT START. Hospital.Screens shipped without `module.json`
            // embedded; the boot pipeline refused it at [validate-config] with
            // "No module.json found for ScreensModule", and nothing here saw it
            // — every other test builds its service by hand and never runs the
            // pipeline. One missing line in a .csproj, and the only way to find
            // it was to start the node.
            var modules = new[]
            {
                typeof(Hospital.Screens.ScreensModule).Assembly,
                typeof(Hospital.Clinical.ClinicalModule).Assembly,
                typeof(Hospital.Access.AccessModule).Assembly,
                typeof(Hospital.Sync.SyncModule).Assembly,
            };

            foreach (var assembly in modules)
            {
                var names = assembly.GetManifestResourceNames();

                Assert.True(
                    names.Any(n => n.EndsWith("module.json", StringComparison.Ordinal)),
                    $"{assembly.GetName().Name} embeds no module.json, so the kernel will refuse "
                        + $"to start. It embeds: {string.Join(", ", names)}");
            }

            return Task.CompletedTask;
        });

        tests.Add("screens", "every list screen's query runs against the real schema", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var declaration = DeclarationLoader.Current;
            var lists = declaration.Screens.Values
                .Where(s => string.Equals(s.Kind, "list", StringComparison.Ordinal))
                .ToList();

            Assert.True(lists.Count >= 85, $"expected the console's list screens; found {lists.Count}.");

            var broken = new List<string>();

            foreach (var screen in lists)
            {
                try
                {
                    // THE SYSTEM CALLER, NOT AN OWNER. Two screens — the wards
                    // and the mobile-money providers — are declared by the cloud
                    // at level `all`, which an owner does not hold on a clinical
                    // module. Using a role here would silently skip them, and
                    // this test exists to run EVERY statement.
                    await service.ListAsync(
                        new ListQuery { Screen = screen.Id, Size = 5 },
                        Caller.System);
                }
                catch (Exception failure)
                {
                    broken.Add($"{screen.Id}: {failure.Message}");
                }
            }

            Assert.True(
                broken.Count == 0,
                "these screens could not be read:\n      " + string.Join("\n      ", broken));
        });

        tests.Add("screens", "a search term runs on every screen that offers one", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var broken = new List<string>();

            foreach (var spec in DeclarationLoader.Current.Queries.Values.Where(q => q.Search.Count > 0))
            {
                try
                {
                    // The apostrophe is deliberate: if a search term ever
                    // reached the statement as text rather than as a parameter,
                    // this is the character that would show it.
                    await service.ListAsync(
                        new ListQuery { Screen = spec.Screen, Q = "O'Brien", Size = 5 },
                        Caller.System);
                }
                catch (Exception failure)
                {
                    broken.Add($"{spec.Screen}: {failure.Message}");
                }
            }

            Assert.True(
                broken.Count == 0,
                "these searches failed:\n      " + string.Join("\n      ", broken));
        });

        tests.Add("screens", "the sidebar a role gets is the one its permissions allow", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            var owner = await service.NavAsync(Owner);
            var cashier = await service.NavAsync(As(Role.Cashier));
            var nurse = await service.NavAsync(As(Role.Nurse));

            var ownerScreens = Ids(owner);
            var cashierScreens = Ids(cashier);
            var nurseScreens = Ids(nurse);

            Assert.True(ownerScreens.Count > cashierScreens.Count,
                "an owner should be offered more screens than a cashier.");

            // THE MATRIX'S OWN FACTS, NOT A GUESS AT THEM. A cashier DOES see
            // the blood bank — `bloodbank` gives them view, because they bill
            // for blood products — and this test asserted otherwise until the
            // matrix was read. What a cashier genuinely has nothing to do with
            // is procurement, where their cell is empty.
            Assert.True(!cashierScreens.Contains("vendors"),
                "a cashier was offered the procurement vendors.");
            Assert.True(!nurseScreens.Contains("accounts"),
                "a nurse was offered the chart of accounts.");
            Assert.True(cashierScreens.Contains("bills"),
                "a cashier was not offered the bills.");

            // AND NO EMPTY HEADINGS. A section whose every row was filtered out
            // tells a cashier that a blood bank exists and they are shut out of
            // it; the console's rule is that a hidden tab is not a locked door.
            foreach (var section in cashier.Sections)
            {
                Assert.True(section.Items.Count > 0,
                    $"the section '{section.Label}' was offered with nothing in it.");
            }
        });

        tests.Add("screens", "a section is a person's own only where they write, or it is everybody's", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            static Dictionary<string, bool> Own(NavView nav) =>
                nav.Sections.ToDictionary(section => section.Id, section => section.Own, StringComparer.Ordinal);

            var cashier = Own(await service.NavAsync(As(Role.Cashier)));
            var nurse = Own(await service.NavAsync(As(Role.Nurse)));
            var owner = Own(await service.NavAsync(Owner));

            // The cashier's work is billing; the ward is somebody else's.
            Assert.True(cashier["billing"], "Billing is not a cashier's own section.");
            Assert.True(cashier.TryGetValue("ward", out var ward) && !ward,
                "the ward was offered to a cashier as their own work.");

            // Overview and Messages are everybody's.
            Assert.True(cashier["messages"] && nurse["messages"], "Messages is not everybody's.");

            // "My till" has no module, so it must not make Billing a nurse's.
            Assert.True(!nurse.TryGetValue("billing", out var billing) || !billing,
                "Billing became a nurse's own section because of the till.");
            Assert.True(nurse["ward"], "the ward is not a nurse's own section.");

            // An owner writes everywhere, so nothing is set aside.
            Assert.True(owner.Values.All(own => own), "an owner had a section set aside as view only.");
        });

        tests.Add("screens", "a hidden section is off the menu, and its screens still open", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            // AN OWNER, DELIBERATELY. The owner holds `all` on every module, so
            // anything missing from THIS menu is missing because it was hidden
            // and not because it was gated — which is the whole distinction the
            // feature rests on.
            var nav = await service.NavAsync(Owner);
            var sections = nav.Sections.Select(section => section.Id).ToHashSet(StringComparer.Ordinal);

            Assert.True(!sections.Contains("blood"),
                "Blood bank is still in the menu. It is listed in the cloud's ConsoleNav::HIDDEN.");
            Assert.True(!sections.Contains("insurance"),
                "Insurance is still in the menu. It is listed in the cloud's ConsoleNav::HIDDEN.");

            // ── AND THIS IS THE HALF THAT MAKES IT A HIDE ───────────────────
            //
            // Hidden means the heading is gone, not the screen. A bookmark, a
            // link in a message and a sync that fills the fridge all still have
            // to work, because the hospital asked for Blood bank to be hidden
            // "for now" — and putting it back must not be a data migration.
            var donors = await service.ListAsync(new ListQuery { Screen = "blood-donors" }, Owner);

            Assert.NotNull(donors);

            var claims = await service.ListAsync(new ListQuery { Screen = "claims" }, Owner);

            Assert.NotNull(claims);
        });

        tests.Add("screens", "the menu pins the landing four, then the person's own department", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var nav = await service.NavAsync(As(Role.Theatre));
            var order = nav.Sections.Select(section => section.Id).ToList();

            // ── THE PINNED BAND: `order < 20` IN THE CLOUD'S OWN TABLE ──────
            //
            // Overview is 10; the 20 December change requests moved Messages,
            // Catalogues and Billing to 12, 14 and 16 so that they land here.
            // Asserting the ORDER rather than mere presence is the point: this
            // is the item the hospital asked for by name.
            var pinned = order.TakeWhile(id => id is "overview" or "messages" or "catalogues" or "billing").ToList();

            Assert.True(pinned.Count > 0 && pinned[0] == "overview",
                "Overview is not the first thing in the menu; it is the landing screen. Got: "
                    + string.Join(" > ", order));

            // A theatre nurse holds nothing on `reports`, so Overview can be the
            // only pinned section she sees. Whichever of the four she DOES get
            // must come before her own department, and in declared order.
            Assert.True(pinned.SequenceEqual(pinned.OrderBy(id => id switch
            {
                "overview" => 10, "messages" => 12, "catalogues" => 14, _ => 16,
            })),
                "the pinned sections are out of the cloud's declared order: " + string.Join(" > ", pinned));

            // ── THEN HER OWN WORK, ABOVE EVERYTHING SHE ONLY READS ──────────
            //
            // Operating theatre is `order` 51, which is NINTH along the life of
            // a patient — under Maternity, Imaging and Clinical coding, none of
            // which she opens. Ranking on `all` is what lifts it.
            var theatre = order.IndexOf("theatre");

            Assert.True(theatre >= 0, "a theatre nurse was offered no theatre section at all.");

            foreach (var later in new[] { "maternity", "imaging", "coding" })
            {
                var at = order.IndexOf(later);

                if (at >= 0)
                {
                    Assert.True(theatre < at,
                        $"'{later}' sits above a theatre nurse's own department. Got: "
                            + string.Join(" > ", order));
                }
            }
        });

        tests.Add("screens", "a screen a role may not open is refused, not quietly emptied", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var refused = false;

            try
            {
                await service.ListAsync(new ListQuery { Screen = "accounts" }, As(Role.Nurse));
            }
            catch (Exception)
            {
                refused = true;
            }

            Assert.True(refused,
                "a nurse read the chart of accounts. The gate is on the nav only, which is not a gate.");
        });

        tests.Add("screens", "a name that is not a screen answers plainly", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var message = "";

            try
            {
                await service.ListAsync(new ListQuery { Screen = "hms_users; drop table" }, Owner);
            }
            catch (KeyNotFoundException missing)
            {
                message = missing.Message;
            }

            Assert.True(
                message.Contains("no screen", StringComparison.Ordinal),
                $"expected a plain refusal; got: {message}");

            // AND THE TABLE IS STILL THERE. The screen name is a dictionary key
            // and never SQL, so the statement was never built at all — but the
            // point of this line is to say so out loud.
            var users = await fixture.Database
                .ScalarAsync<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'hms_users'");

            Assert.Equal(1L, users);
        });

        tests.Add("screens", "a password hash never leaves the node, whatever a screen asks for", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync(
                "hms_users",
                "44444444-4444-4444-8444-444444444444",
                rev: 1,
                updatedAt: "2026-01-01 00:00:00",
                ("username", "grace"),
                ("full_name", "Grace Atim"),
                ("password_hash", "$2y$10$averysecrethashindeed"),
                ("is_active", 1));

            var service = await ServiceAsync(fixture);
            var staff = await service.ListAsync(new ListQuery { Screen = "staff" }, Owner);

            Assert.Equal(1, staff.Rows.Count);
            Assert.Equal("grace", staff.Rows[0]["username"]?.ToString() ?? "");

            Assert.True(
                !staff.Rows[0].ContainsKey("password_hash"),
                "the staff screen sent a password hash to the browser.");
        });

        tests.Add("screens", "every action is either planned against the schema or refused by name", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var planner = await PlannerAsync(fixture);
            var total = DeclarationLoader.Current.Actions.Count;

            Assert.Equal(total, planner.Plans.Count + planner.Refused.Count);

            // NOT A TARGET, A FLOOR. The number moves when the cloud adds
            // actions; it must not move DOWN without somebody noticing, because
            // that means writes this node used to do it no longer offers.
            //
            // 195 of 257 on 20 December 2026. The sixty-two it refuses are not a
            // backlog, they are seven honest answers:
            //
            //   27  need a column no form supplies and nothing here can derive —
            //       a gestation in weeks, an ICD-10 chapter, the payer behind a
            //       membership.
            //   18  enter line items as a grid, and would need several rows to
            //       agree with each other in one act.
            //    5  import a CSV, and a branch node has no importer.
            //    4  hang a row off a column this branch's schema does not have.
            //    3  are the till lifecycle — opening, closing and extending a
            //       shift. See ActionPlanner.Policy: which shift a moment belongs
            //       to is arithmetic over the hospital's day and night start
            //       times, and closing one counts the drawer against a sum.
            //    3  would write a credential this node must never hold.
            //    1  folds a patient's whole history onto another record, and one
            //       belongs to a screen with no table at all.
            //
            // Each is refused BY NAME with that reason, so the console greys the
            // button and says it.
            Assert.True(
                planner.Plans.Count >= 195,
                $"only {planner.Plans.Count} of {total} actions could be planned; "
                    + "something stopped resolving. Refused: "
                    + string.Join(" | ", planner.Refused.Select(r => r.Key + ": " + r.Value)));

            foreach (var (key, reason) in planner.Refused)
            {
                Assert.True(
                    reason.Length > 20,
                    $"'{key}' is refused with a reason too short to show anyone: {reason}");
            }
        });

        tests.Add("screens", "a credential write is refused by policy, not by accident", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var planner = await PlannerAsync(fixture);

            // THE SCHEMA WOULD TAKE THESE. `hms_users` has `password_hash` and
            // `hms_branches` has `sync_key`, so nothing but the stated policy
            // stops a branch node writing a credential — which is the whole of
            // why signing in goes to the cloud every time.
            foreach (var key in new[] { "user.password", "branch.sync-key", "momo.provider-token" })
            {
                Assert.True(
                    !planner.Supports(key, out var why),
                    $"'{key}' was planned. A branch node must never write a credential.");

                Assert.True(
                    why is not null && why.Contains("cloud", StringComparison.OrdinalIgnoreCase),
                    $"'{key}' is refused, but not for the stated reason: {why}");
            }
        });

        tests.Add("screens", "a write lands, carries the branch and revision, and is audited", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            var written = await service.WriteAsync(
                new WriteRequest
                {
                    Action = "vendor.create",
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["code"] = "ACME",
                        ["name"] = "Acme Supplies",
                        ["phone"] = "0770000000",
                    },
                },
                As(Role.Admin));

            Assert.True(written.Id.Length > 0, "the write returned no id.");

            var row = await fixture.Database.QueryOneAsync(
                "SELECT * FROM hms_vendors WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = written.Id });

            Assert.True(row is not null, "the vendor was not written.");
            Assert.Equal("Acme Supplies", row!.Field<string>("name") ?? "");
            Assert.Equal(fixture.BranchId, row.Field<string>("branch_id") ?? "");
            Assert.Equal(0L, row.Field<long>("is_voided"));

            // THE REVISION IS WHAT THE SYNC PUSHES ON. A row written without one
            // would sit on this node for ever and reach the cloud never.
            Assert.True(row.Field<long>("rev") > 0, "the vendor was written without a revision.");

            var audited = await fixture.Database.ScalarAsync<long>(
                "SELECT COUNT(*) FROM hms_audit_log WHERE entity_id = :id AND action = 'vendor.create'",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = written.Id });

            Assert.Equal(1L, audited);
        });

        tests.Add("screens", "every declared panel query runs against the real schema", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var declaration = DeclarationLoader.Current;
            var schema = await SchemaCatalogue.ReadAsync(fixture.Database);

            // THE SAME SWEEP THE LIST SCREENS GET, for the same reason: a panel
            // query that does not compile is an empty panel for ever, and an
            // empty panel reads as "this patient has none" rather than as a
            // fault. Sixteen statements, each run once against a real database.
            Assert.True(declaration.Panels.Count >= 16, "panels stopped being declared.");

            foreach (var (key, panel) in declaration.Panels)
            {
                var (sql, parameters) = QueryBuilder.Panel(
                    panel,
                    fixture.BranchId,
                    "00000000-0000-4000-8000-000000000000",
                    25,
                    schema.Has(panel.Query.Table, "is_voided"));

                try
                {
                    await fixture.Database.QueryAsync(sql, parameters);
                }
                catch (Exception e)
                {
                    Assert.True(false, $"the '{key}' panel does not run: {e.Message}\n{sql}");
                }
            }
        });

        tests.Add("screens", "a panel this node cannot assemble says so", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var declaration = DeclarationLoader.Current;

            // A BILL, A CLAIM FORM, A LAB SHEET AND WHAT IS LEFT ON A PACKAGE are
            // worked out in the cloud across several tables. They must not come
            // back as a silently empty panel: "no allergies recorded" and "this
            // node cannot show you the allergies" are different sentences and
            // only one of them is true.
            //
            // NAMED PANEL BY PANEL, NOT BY RECORD. A patient's package shows
            // what was USED here — that is a table on this branch — beside a
            // balance that is not, so the two sit in one record and only one of
            // them is assembled upstream.
            foreach (var (slug, panelId) in new[]
                     {
                         ("bills", "invoice"),
                         ("claims", "form"),
                         ("lab", "sheet"),
                         ("packages-held", "remaining"),
                     })
            {
                if (!declaration.Details.TryGetValue(slug, out var detail)) { continue; }

                Assert.True(
                    detail.Panels.Any(p => string.Equals(p.Id, panelId, StringComparison.Ordinal)),
                    $"'{slug}' no longer declares a '{panelId}' panel — this test is naming one that is gone.");

                Assert.True(
                    !declaration.Panels.ContainsKey(slug + "." + panelId),
                    $"'{slug}.{panelId}' now has a query — if that is right, this test should name "
                        + "whichever panels are still assembled in the cloud instead.");
            }

            await Task.CompletedTask;
        });

        tests.Add("screens", "every document number has its own letter", () =>
        {
            // THE DOC COMMENT ON NumberSequence.Documents CLAIMS THIS, so it has
            // to be checked. A receipt and a referral both begin with R; derived
            // letters would print the same number for two different documents
            // and a clerk reading one down a telephone could not say which.
            var letters = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var (column, document) in NumberSequence.Documents)
            {
                Assert.True(
                    !letters.TryGetValue(document.Letter, out var taken),
                    $"{column} and {taken} both render as '{document.Letter}'.");

                letters[document.Letter] = column;
            }

            return Task.CompletedTask;
        });

        tests.Add("screens", "a numbered record gets this branch's next number", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            var written = await service.WriteAsync(
                new WriteRequest
                {
                    Action = "asset.register",
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["name"] = "Autoclave",
                        ["category"] = "equipment",
                    },
                },
                As(Role.Admin));

            var number = await fixture.Database.ScalarAsync<string>(
                "SELECT asset_no FROM hms_assets WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = written.Id });

            // THE BRANCH CODE IS IN IT, which is the whole of why two offline
            // branches can both number an asset without asking each other.
            Assert.Equal(fixture.BranchCode + "-S-000001", number ?? "");
        });

        tests.Add("screens", "a form submitted as JSON writes, as a browser sends it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            // EVERY OTHER WRITE TEST HANDS THE SERVICE CLR VALUES and the real
            // console does not: the codec fills Values with JsonElement, and
            // SQLite answers one with "No mapping exists from object type
            // System.Text.Json.JsonElement". It was a 500 at the moment of
            // saving, after the form had validated, and no test saw it until
            // somebody pressed Save in a browser.
            var body = System.Text.Json.JsonDocument.Parse(
                """
                {
                  "title": "Water off on Tuesday",
                  "body": "The main is being replaced.",
                  "is_pinned": true,
                  "audience_role": null
                }
                """);

            var values = new Dictionary<string, object?>(StringComparer.Ordinal);

            foreach (var property in body.RootElement.EnumerateObject())
            {
                values[property.Name] = property.Value;
            }

            var written = await service.WriteAsync(
                new WriteRequest { Action = "notice.post", Values = values },
                Owner);

            var row = await fixture.Database.QueryOneAsync(
                "SELECT title, is_pinned, audience_role, posted_at FROM hms_notices WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = written.Id });

            Assert.True(row is not null, "the notice was not written.");
            Assert.Equal("Water off on Tuesday", row!.Field<string>("title") ?? "");

            // A JSON true has to land as the integer the column holds, or every
            // list filtering on it skips the row.
            Assert.Equal(1L, row.Field<long>("is_pinned"));

            // A JSON null is a null, not the string "null".
            Assert.True(row["audience_role"] is null, "a JSON null was stored as a value.");

            // And posted_at, which no form asks for, was filled by the planner.
            Assert.True(
                (row.Field<string>("posted_at") ?? "").Length > 0,
                "posted_at was left empty, so the fill never ran.");
        });

        tests.Add("screens", "a void marks the row and keeps it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            var written = await service.WriteAsync(
                new WriteRequest
                {
                    Action = "notice.post",
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["title"] = "Water off on Tuesday",
                        ["body"] = "The main is being replaced.",
                    },
                },
                Owner);

            await service.WriteAsync(
                new WriteRequest
                {
                    Action = "notice.remove",
                    Id = written.Id,
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["reason"] = "posted in error",
                    },
                },
                Owner);

            // STILL THERE, AND MARKED. This node does not delete: a notice that
            // was up for an hour is a thing that happened.
            var row = await fixture.Database.QueryOneAsync(
                "SELECT * FROM hms_notices WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = written.Id });

            Assert.True(row is not null, "the void deleted the row instead of marking it.");
            Assert.Equal(1L, row!.Field<long>("is_voided"));

            // AND IT IS OUT OF THE LIST, because every query filters voided rows.
            var listed = await service.ListAsync(new ListQuery { Screen = "notices" }, Owner);

            Assert.Equal(0, listed.Rows.Count);

            var asked = await service.ListAsync(
                new ListQuery { Screen = "notices", Voided = true },
                Owner);

            Assert.Equal(1, asked.Rows.Count);
        });

        tests.Add("screens", "a form that is filled in wrongly is refused field by field", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            IReadOnlyDictionary<string, string> errors = new Dictionary<string, string>();

            try
            {
                await service.WriteAsync(
                    new WriteRequest
                    {
                        Action = "vendor.create",
                        Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["name"] = "",
                        },
                    },
                    As(Role.Admin));
            }
            catch (ScreenValidationException invalid)
            {
                errors = invalid.Errors;
            }

            Assert.True(errors.Count > 0, "an empty required field was accepted.");

            // NOTHING WAS WRITTEN. The check runs before the transaction opens,
            // so a refused form leaves no half-made row behind.
            var vendors = await fixture.Database.ScalarAsync<long>("SELECT COUNT(*) FROM hms_vendors");

            Assert.Equal(0L, vendors);
        });

        tests.Add("screens", "an action a role may not run is refused before the form is read", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);
            var refused = false;

            try
            {
                await service.WriteAsync(
                    new WriteRequest
                    {
                        Action = "vendor.create",
                        Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["code"] = "ACME",
                            ["name"] = "Acme Supplies",
                        },
                    },
                    As(Role.Nurse));
            }
            catch (Exception)
            {
                refused = true;
            }

            Assert.True(refused, "a nurse added a vendor to the procurement catalogue.");

            var vendors = await fixture.Database.ScalarAsync<long>("SELECT COUNT(*) FROM hms_vendors");

            Assert.Equal(0L, vendors);
        });

        tests.Add("screens", "a record from another branch cannot be changed from here", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // A ROW THAT SYNCED DOWN FROM A SIBLING BRANCH. It is in this
            // database — that is how the cloud works — and it is not this
            // branch's to edit.
            await fixture.Database.ExecuteAsync(
                "INSERT INTO hms_notices (id, title, body, posted_at, branch_id, rev, device_id, "
                + "is_voided, created_at, updated_at) VALUES (:id, 'Elsewhere', 'Not ours', "
                + "'2026-01-01 00:00:00', :branch, 1, 'other', 0, "
                + "'2026-01-01 00:00:00', '2026-01-01 00:00:00')",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "99999999-9999-4999-8999-999999999999",
                    ["branch"] = "22222222-2222-4222-8222-222222222222",
                });

            var service = await ServiceAsync(fixture);
            var refused = false;

            try
            {
                await service.WriteAsync(
                    new WriteRequest
                    {
                        Action = "notice.remove",
                        Id = "99999999-9999-4999-8999-999999999999",
                        Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["reason"] = "not mine to remove",
                        },
                    },
                    Owner);
            }
            catch (KeyNotFoundException)
            {
                refused = true;
            }

            Assert.True(refused, "a branch voided another branch's notice.");

            var row = await fixture.Database.QueryOneAsync(
                "SELECT is_voided FROM hms_notices WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "99999999-9999-4999-8999-999999999999",
                });

            Assert.Equal(0L, row!.Field<long>("is_voided"));
        });

        tests.Add("screens", "every screen the cloud declares has a query or is computed", async () =>
        {
            await Task.CompletedTask;

            var declaration = DeclarationLoader.Current;

            // The loader throws on a mismatch, so reaching this line is most of
            // the test. The counts are here so that a declaration which quietly
            // lost half its screens is a failure rather than a smaller console.
            Assert.True(
                declaration.Screens.Count >= 98,
                $"the console declares only {declaration.Screens.Count} screens.");

            Assert.True(
                declaration.Sections.Count >= 15,
                $"the console declares only {declaration.Sections.Count} sections.");

            Assert.True(
                declaration.Details.Count >= 52,
                $"only {declaration.Details.Count} kinds of record open.");
        });

        tests.Add("screens", "a correction opens on the record's current values", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            var written = await service.WriteAsync(
                new WriteRequest
                {
                    Action = "medicine.add",
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["name"] = "Amoxicillin",
                        ["composition"] = "Amoxicillin trihydrate",
                        ["unit"] = "capsule",
                        ["sell_price"] = 1200,
                    },
                },
                As(Role.Admin));

            var form = await service.FormAsync("medicine.update", written.Id, As(Role.Admin));

            // THE COMPLAINT THIS TEST EXISTS FOR. The form's first group is
            // headed "Which medicine"; opening it empty while standing on that
            // medicine reads as a question rather than as a correction, and
            // every box left alone is a column the writer leaves alone.
            Assert.True(form.Values is not null, "the correction form came back with no values.");
            Assert.Equal("Amoxicillin", Convert.ToString(form.Values!["name"]) ?? "");
            Assert.Equal(
                "Amoxicillin trihydrate",
                Convert.ToString(form.Values["composition"]) ?? "");

            // A COLUMN THAT IS NULL IS LEFT OUT, not sent as null: an empty box
            // and a box holding the word "null" are different things to look at.
            Assert.False(
                form.Values.ContainsKey("strength"),
                "a column with no value was sent anyway.");

            // The console only says "emptying a box keeps its value" where that
            // is true, and it is true exactly when the boxes arrive filled.
            Assert.True(form.KeepsBlank, "a filled-in form did not say that a blank box keeps its value.");
        });

        tests.Add("screens", "a form opens empty where there is nothing to fill it from", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = await ServiceAsync(fixture);

            // FROM A LIST, WITH NO RECORD BEHIND IT.
            var listed = await service.FormAsync("medicine.update", null, As(Role.Admin));

            Assert.True(listed.Values is null, "a form opened on no record still came back with values.");
            Assert.False(listed.KeepsBlank, "a form with nothing in it claimed a blank box keeps a value.");

            var written = await service.WriteAsync(
                new WriteRequest
                {
                    Action = "medicine.add",
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["name"] = "Paracetamol",
                        ["unit"] = "tablet",
                        ["sell_price"] = 500,
                    },
                },
                As(Role.Admin));

            // AN INSERT NEVER PREFILLS, even standing on a record. "Add a
            // medicine" opened from one medicine's page is still a new medicine,
            // and filling it with the one being looked at would make a duplicate
            // the easiest thing on the screen to create.
            var insert = await service.FormAsync("medicine.add", written.Id, As(Role.Admin));

            Assert.True(insert.Values is null, "an insert form was filled in from a record.");

            // ANOTHER BRANCH'S ID SHOWS NOTHING. The read carries the same branch
            // in its WHERE clause as the write, so a pasted id cannot put a
            // sibling branch's row on this screen.
            var elsewhere = await service.FormAsync(
                "medicine.update",
                "11111111-1111-4111-8111-111111111111",
                As(Role.Admin));

            Assert.True(elsewhere.Values is null, "an id this branch does not own came back with values.");
        });
    }

    private static readonly Caller Owner = As(Role.Owner);

    private static Caller As(string role) =>
        new()
        {
            UserId = "33333333-3333-4333-8333-333333333333",
            Username = "test-" + role,
            Roles = [role],
        };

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

    private static HashSet<string> Ids(NavView nav) =>
        nav.Sections.SelectMany(s => s.Items).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
}
