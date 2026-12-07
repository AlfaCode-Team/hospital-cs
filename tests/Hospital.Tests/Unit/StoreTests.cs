using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Data;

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
    }

    private static async Task<long> CurrentRevAsync(Fixture fixture) =>
        await fixture.Database.ScalarAsync<long>(
            "SELECT current_rev FROM hms_sync_state WHERE branch_id = :branch",
            new Dictionary<string, object?> { ["branch"] = fixture.BranchId }).ConfigureAwait(false);
}
