using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Data;
using Hospital.Data.Printing;

namespace Hospital.Tests.Unit;

/// <summary>What the SQLite adapter and the unit of work guarantee.</summary>
public static class StoreTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("store", "a statement inside a transaction does not deadlock on its own gate", async () =>
        {
            // THE REGRESSION THIS SUITE EXISTS FOR, and it is not a hypothetical:
            // the adapter tracked "this flow holds the gate" in an
            // AsyncLocal<bool> written INSIDE the async BeginTransactionAsync.
            // An AsyncLocal written in an async method is written into that
            // method's own copy of the execution context, so the caller never saw
            // it — and the first statement after the first BEGIN waited for ever
            // on a semaphore its own flow was holding. The node hung while
            // provisioning its own database, and nothing about the code looked
            // wrong.
            //
            // A hang is not a failure a test can report, so this test is bounded:
            // it fails rather than hanging the suite.
            await using var fixture = await Fixture.CreateAsync();

            var work = fixture.Work.WriteAsync(
                "tester",
                async stamp =>
                {
                    await fixture.Database.ExecuteAsync(
                        "INSERT INTO hms_patients (id, patient_no, full_name, branch_id, rev, device_id, "
                        + "is_voided, created_at, updated_at) VALUES (:id, 'T-1', 'Inside Transaction', "
                        + ":branch, :rev, 'test', 0, :at, :at)",
                        new Dictionary<string, object?>
                        {
                            ["id"] = UnitOfWork.NewId(),
                            ["branch"] = stamp.BranchId,
                            ["rev"] = stamp.Rev,
                            ["at"] = stamp.At,
                        });

                    return 1;
                });

            var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10)));

            if (finished != work)
            {
                Assert.Fail(
                    "A statement issued inside the transaction never completed — the gate is not "
                    + "re-entrant for the flow that owns the transaction.");
            }

            await work;
            Assert.Equal(1, await fixture.CountAsync("hms_patients"));
        });

        tests.Add("store", "a throw inside a unit of work rolls the whole act back", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await fixture.Work.WriteAsync<int>(
                    "tester",
                    async stamp =>
                    {
                        await fixture.Database.ExecuteAsync(
                            "INSERT INTO hms_patients (id, patient_no, full_name, branch_id, rev, device_id, "
                            + "is_voided, created_at, updated_at) VALUES (:id, 'T-2', 'Rolled Back', "
                            + ":branch, :rev, 'test', 0, :at, :at)",
                            new Dictionary<string, object?>
                            {
                                ["id"] = UnitOfWork.NewId(),
                                ["branch"] = stamp.BranchId,
                                ["rev"] = stamp.Rev,
                                ["at"] = stamp.At,
                            });

                        throw new InvalidOperationException("the second half of the act failed");
                    }));

            Assert.Equal(0, await fixture.CountAsync("hms_patients"));

            // AND THE REVISION WENT BACK TOO. It is reserved INSIDE the
            // transaction precisely so a failed act does not burn a number: a
            // gap in `rev` is not fatal, but a gap means the push's "is there
            // anything after this" arithmetic is reasoning about revisions that
            // never existed.
            Assert.Equal(0L, await CurrentRevAsync(fixture));

            // The connection is usable afterwards: a rollback that left the
            // transaction open would make every later statement fail.
            Assert.False(fixture.Database.InTransaction);
            Assert.Equal(0, await fixture.CountAsync("hms_visits"));
        });

        tests.Add("store", "one unit of work takes exactly one revision", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var first = await fixture.Work.WriteAsync("tester", stamp => Task.FromResult(stamp.Rev));
            var second = await fixture.Work.WriteAsync("tester", stamp => Task.FromResult(stamp.Rev));

            Assert.Equal(1L, first);
            Assert.Equal(2L, second);
            Assert.Equal(2L, await CurrentRevAsync(fixture));
        });

        tests.Add("store", "upsert with no update columns inserts but never overwrites", async () =>
        {
            // THE CASE THAT CARRIES THE SYNC CURSOR. EnsureStateRowAsync upserts
            // hms_sync_state with an empty update list, so starting a node that
            // already has a cursor must not rewind it to zero. An empty list has
            // to compile to DO NOTHING; the obvious reading — "no columns named,
            // so update them all" — would silently reset the cursor on every
            // start and re-push the entire database.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.Database.UpsertAsync(
                "hms_settings",
                new Dictionary<string, object?>
                {
                    ["id"] = "s1",
                    ["setting_key"] = "clinic.name",
                    ["setting_value"] = "First",
                    ["created_at"] = "2026-01-01 00:00:00",
                    ["updated_at"] = "2026-01-01 00:00:00",
                },
                ["id"],
                updateColumns: []);

            await fixture.Database.UpsertAsync(
                "hms_settings",
                new Dictionary<string, object?>
                {
                    ["id"] = "s1",
                    ["setting_key"] = "clinic.name",
                    ["setting_value"] = "Second",
                    ["created_at"] = "2026-01-01 00:00:00",
                    ["updated_at"] = "2026-02-02 00:00:00",
                },
                ["id"],
                updateColumns: []);

            Assert.Equal("First", await fixture.ValueOfAsync("hms_settings", "s1", "setting_value"));
            Assert.Equal(1, await fixture.CountAsync("hms_settings"));
        });

        tests.Add("store", "upsert naming no columns updates every non-conflict column", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var row = new Dictionary<string, object?>
            {
                ["id"] = "s2",
                ["setting_key"] = "clinic.phone",
                ["setting_value"] = "First",
                ["created_at"] = "2026-01-01 00:00:00",
                ["updated_at"] = "2026-01-01 00:00:00",
            };

            await fixture.Database.UpsertAsync("hms_settings", row, ["id"]);

            row["setting_value"] = "Second";
            await fixture.Database.UpsertAsync("hms_settings", row, ["id"]);

            Assert.Equal("Second", await fixture.ValueOfAsync("hms_settings", "s2", "setting_value"));
        });

        tests.Add("store", "a vendor failure arrives as a RepositoryException", async () =>
        {
            // NO SqliteException ESCAPES THE ADAPTER. A caller that had to catch
            // one would be coupled to Microsoft.Data.Sqlite, which is the whole
            // thing the port exists to keep out of the rest of the application.
            await using var fixture = await Fixture.CreateAsync();

            var error = await Assert.ThrowsAsync<RepositoryException>(() =>
                fixture.Database.QueryAsync("SELECT * FROM a_table_that_is_not_there"));

            Assert.Contains(error.Message, "a_table_that_is_not_there");
        });

        // ── Taking a schema change onto a store that already exists ─────────
        //
        // THE GAP THESE CLOSE. EnsureSchemaAsync worked at object level: a table
        // whose NAME was present was skipped whole, so a release that added a
        // column reached new installations only and every node already in a
        // clinic kept the old table. Nothing reported it, because SyncService
        // trims an unknown column off an incoming row rather than rejecting it.
        // `hms_visits` went three columns behind exactly that way.

        tests.Add("store", "an existing table gains a column the schema has added", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // Stand in for a node provisioned by an older release: drop one of
            // the three consultation columns and re-run the schema. Dropping is
            // something only this test does; the pass itself never drops.
            await fixture.Database.ExecuteAsync(
                "ALTER TABLE \"hms_visits\" DROP COLUMN \"fee_required\"");

            Assert.False(
                await HasColumnAsync(fixture, "hms_visits", "fee_required"),
                "The arrangement failed: the column is still there.");

            var created = await LocalStore.EnsureSchemaAsync(fixture.Database);

            Assert.True(
                await HasColumnAsync(fixture, "hms_visits", "fee_required"),
                "An existing table did not gain the column the embedded schema declares.");

            // AND IT IS NOT REPORTED AS A NEW DATABASE. The return value answers
            // "did this call create the schema", which decides whether the host
            // announces a brand new empty store to somebody who has just opened
            // a hospital's own.
            Assert.Equal(0, created, "Adding a column counted as creating the schema.");
        });

        tests.Add("store", "a column whose comment contains a comma is still added", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // THE COMMA IS THE WHOLE POINT OF THIS TEST. The column pass split
            // a CREATE TABLE on top-level commas and only then threw the `--`
            // lines away, so a comma inside a comment cut the comment in half
            // and the half carrying the column that followed began with prose
            // instead of a quoted name. The column was discarded in silence.
            //
            // THREE REAL COLUMNS WERE BEING LOST THIS WAY — hms_visits
            // .consultation_service_id, hms_users.email and
            // hms_shifts.extended_until — every one of them on nodes already
            // installed in a clinic, which is precisely the failure this pass
            // exists to prevent. The comments in the embedded schema are
            // paragraphs of English; the next one will contain a comma too.
            foreach (var (table, column) in new[]
            {
                ("hms_visits", "consultation_service_id"),
                ("hms_shifts", "extended_until"),
            })
            {
                await fixture.Database.ExecuteAsync(
                    $"ALTER TABLE \"{table}\" DROP COLUMN \"{column}\"");

                Assert.False(
                    await HasColumnAsync(fixture, table, column),
                    $"The arrangement failed: {table}.{column} is still there.");
            }

            await LocalStore.EnsureSchemaAsync(fixture.Database);

            Assert.True(
                await HasColumnAsync(fixture, "hms_visits", "consultation_service_id"),
                "The column the cloud gates the doctor on never reached an installed node.");

            Assert.True(
                await HasColumnAsync(fixture, "hms_shifts", "extended_until"),
                "A column whose comment contains a comma was dropped by the upgrade pass.");
        });

        tests.Add("store", "a printer set up by an older release gains its make and keeps its behaviour", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // A NODE THAT HAS BEEN IN A CLINIC SINCE BEFORE THE MAKE WAS ASKED
            // FOR. Its till printer is a row with no `model`, and the column
            // pass is the only thing that will ever give it one — this table is
            // local, so no sync and no migration reaches it.
            await fixture.Database.ExecuteAsync(
                "ALTER TABLE \"node_printers\" DROP COLUMN \"model\"");

            await fixture.Database.ExecuteAsync(
                "INSERT INTO \"node_printers\" "
                + "(id, name, role, transport, address, paper, is_default, is_enabled, cut_paper, "
                + "open_drawer, created_at, updated_at) VALUES "
                + "('pr-old', 'Front desk thermal', 'receipt', 'tcp', '10.0.0.31:9100', 'roll80', "
                + "1, 1, 1, 0, '2026-12-01 08:00:00', '2026-12-01 08:00:00')");

            await LocalStore.EnsureSchemaAsync(fixture.Database);

            Assert.True(
                await HasColumnAsync(fixture, "node_printers", "model"),
                "An installed node never gained the column, so its printer has no make at all.");

            var registry = new PrinterRegistry(fixture.Database, fixture.Clock);
            var printer = await registry.FindAsync("pr-old");

            Assert.True(printer is not null, "The printer that was already there has gone.");

            // AND IT PRINTS EXACTLY AS IT DID. The default is an 80mm roll cut
            // with GS V 66 0, which is what the document builder used to send
            // unconditionally; a different default would arrive in a clinic as a
            // roll of wasted paper on the first morning after an update.
            Assert.Equal(PrinterModel.Fallback, printer!.Model);
            Assert.Equal(CutCommand.FeedAndCut, printer.CutStyle);
            Assert.Equal(48, printer.Columns);
            Assert.True(printer.CutPaper, "The printer stopped cutting the paper.");
        });

        tests.Add("store", "the column pass leaves existing data and extra columns alone", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync(
                "hms_visits",
                "v-upgrade",
                rev: 1,
                updatedAt: "2026-12-16 08:00:00",
                ("visit_no", "V-1"),
                ("patient_id", "p-1"),
                ("type", "opd"),
                ("status", "waiting_doctor"));

            // A column this build does not declare, standing in for a node that
            // has been downgraded. Dropping it would delete a hospital's data.
            await fixture.Database.ExecuteAsync(
                "ALTER TABLE \"hms_visits\" ADD COLUMN \"from_a_newer_release\" TEXT");

            await LocalStore.EnsureSchemaAsync(fixture.Database);

            Assert.True(
                await HasColumnAsync(fixture, "hms_visits", "from_a_newer_release"),
                "The pass dropped a column the embedded schema does not declare.");

            Assert.Equal(
                "waiting_doctor",
                await fixture.ValueOfAsync("hms_visits", "v-upgrade", "status"));

            // The row that predates the gate reads as owing nothing, which is
            // what was true of it — see the migration's own reasoning.
            Assert.Equal(
                0L,
                await fixture.Database.ScalarAsync<long>(
                    "SELECT fee_required FROM hms_visits WHERE id = 'v-upgrade'"));
        });

        tests.Add("store", "running the schema twice changes nothing the second time", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // The ordinary case, and the one that runs on every single start:
            // a complete store must produce no statements at all.
            Assert.Equal(0, await LocalStore.EnsureSchemaAsync(fixture.Database));
            Assert.Equal(0, await LocalStore.EnsureSchemaAsync(fixture.Database));
        });
    }

    /// <summary>Whether a table has a column, asked of the database itself.</summary>
    private static async Task<bool> HasColumnAsync(Fixture fixture, string table, string column)
    {
        var rows = await fixture.Database
            .QueryAsync($"PRAGMA table_info(\"{table}\")")
            .ConfigureAwait(false);

        foreach (var row in rows)
        {
            if (string.Equals(row.Field<string>("name"), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<long> CurrentRevAsync(Fixture fixture) =>
        await fixture.Database.ScalarAsync<long>(
            "SELECT current_rev FROM hms_sync_state WHERE branch_id = :branch",
            new Dictionary<string, object?> { ["branch"] = fixture.BranchId }).ConfigureAwait(false);
}
