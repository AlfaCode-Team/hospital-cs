using System.Collections.Generic;
using System.Threading.Tasks;
using Hospital.Data;

namespace Hospital.Tests.Unit;

/// <summary>
/// That no change to this branch's data can go unattributed.
/// </summary>
/// <remarks>
/// These test the LEDGER rather than the pipeline stage on top of it, because the
/// ledger is where the thinking is. <see cref="AuditFallbackStage"/> reads two
/// booleans and writes a line; the question that can actually be got wrong is
/// whether those booleans are visible to the right code, and that is what is
/// asserted here.
/// </remarks>
public static class AuditTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("audit", "a committed write with no audit line is reported as silent", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            using var scope = WriteLedger.Begin();

            await InsertPatientAsync(fixture, "A-1", "Silent Write");

            Assert.True(scope.Ledger.Wrote, "The committed insert should have marked the ledger.");
            Assert.False(scope.Ledger.Audited, "Nothing audited it, so it must not read as audited.");
            Assert.True(scope.Ledger.IsSilent, "A write nobody explained is exactly what IsSilent means.");
        });

        tests.Add("audit", "an audited write is not silent", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            using var scope = WriteLedger.Begin();

            await InsertPatientAsync(fixture, "A-2", "Explained Write");

            await fixture.Audit.RecordAsync(
                "patient.registered", "hms_patients", "A-2", "user-1", "clerk");

            Assert.True(scope.Ledger.Wrote);
            Assert.True(scope.Ledger.Audited, "The audit line should have marked the ledger.");
            Assert.False(scope.Ledger.IsSilent, "An explained act must not draw a fallback line.");
        });

        tests.Add("audit", "an act that writes nothing is not silent", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            using var scope = WriteLedger.Begin();

            // A READ. The whole point of the ledger costing nothing on read paths is
            // that this is the common case, and it must not produce a line: an audit
            // log with one row per page view is an audit log nobody reads.
            await fixture.Database.QueryAsync("SELECT id FROM hms_patients LIMIT 1");

            Assert.False(scope.Ledger.Wrote, "A query is not a write.");
            Assert.False(scope.Ledger.IsSilent, "Nothing changed, so there is nothing to explain.");
        });

        tests.Add("audit", "a rolled-back act is not reported as a write", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            using var scope = WriteLedger.Begin();

            try
            {
                await fixture.Work.WriteAsync<int>("tester", _ =>
                    throw new System.InvalidOperationException("the act failed"));
            }
            catch (System.InvalidOperationException)
            {
                // Expected: the point is what the ledger says afterwards.
            }

            // THE MARK IS AFTER THE COMMIT, NOT BEFORE THE BODY. Marked earlier, a
            // transaction that rolled back would still have produced a "something
            // changed here" line for a change that never happened — a false entry in
            // the one table that must not contain any.
            Assert.False(scope.Ledger.Wrote, "A rolled-back transaction changed nothing.");
            Assert.False(scope.Ledger.IsSilent);
        });

        tests.Add("audit", "a mark made deep in an async chain is visible to the scope that opened it", async () =>
        {
            // THE REGRESSION THIS GUARDS, and it is the same one StoreTests records
            // against the adapter's gate: an AsyncLocal ASSIGNED inside an async
            // method is assigned into that method's own copy of the execution
            // context, so the caller never sees it. That is why the ledger is a
            // mutable object behind the AsyncLocal rather than a bool inside it —
            // the reference is published once, before the await, and every frame
            // below mutates the same instance.
            await using var fixture = await Fixture.CreateAsync();

            using var scope = WriteLedger.Begin();

            await ThreeFramesDownAsync(fixture);

            Assert.True(
                scope.Ledger.Wrote,
                "A write three async frames down must be visible to the stage that opened the ledger.");
        });

        tests.Add("audit", "no ledger means no bookkeeping and no error", async () =>
        {
            // A JOB, A CLI COMMAND, OR A TEST CALLING A SERVICE DIRECTLY. Recording
            // the bookkeeping is not a precondition of doing the work, so every
            // method is a no-op when nothing opened a ledger.
            await using var fixture = await Fixture.CreateAsync();

            Assert.True(WriteLedger.Current is null, "No scope was opened, so there is no ledger.");

            await InsertPatientAsync(fixture, "A-3", "No Ledger");

            Assert.True(WriteLedger.Current is null, "A write must not conjure one into being.");
        });

        tests.Add("audit", "the scope restores whatever was ambient before it", () =>
        {
            Assert.True(WriteLedger.Current is null);

            using (var outer = WriteLedger.Begin())
            {
                WriteLedger.NoteWrite();

                using (WriteLedger.Begin())
                {
                    Assert.False(
                        WriteLedger.Current!.Wrote,
                        "An inner scope starts clean rather than inheriting the outer one's marks.");
                }

                Assert.True(
                    WriteLedger.Current!.Wrote,
                    "Leaving the inner scope must restore the outer ledger, marks and all.");

                Assert.True(ReferenceEquals(outer.Ledger, WriteLedger.Current));
            }

            Assert.True(WriteLedger.Current is null, "The outermost scope restores 'none'.");

            return Task.CompletedTask;
        });

        tests.Add("audit", "sign-in and sign-out are audited by name", async () =>
        {
            // THE THREE LINES THE FALLBACK CANNOT WRITE. The login route is
            // unguarded — there is no identity until it succeeds — so these are
            // recorded by AccessService itself, with the cloud's own action strings
            // so that branch lines and cloud lines read as one list.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.Audit.RecordAsync("login.success", "hms_sessions", null, "user-1", "clerk");
            await fixture.Audit.RecordAsync("logout", "hms_sessions", null, "user-1", "clerk");

            var actions = await fixture.Database.QueryAsync(
                "SELECT action, user_id FROM hms_audit_log ORDER BY rev ASC");

            Assert.Equal(2, actions.Count);
            Assert.Equal("login.success", actions[0].Field<string>("action"));
            Assert.Equal("logout", actions[1].Field<string>("action"));
            Assert.Equal("user-1", actions[1].Field<string>("user_id"));
        });

        tests.Add("audit", "every audit line carries its own revision", async () =>
        {
            // RULE 1 OF AuditTrail, RESTATED AS A TEST. A line written with rev 0
            // satisfies "rev > your cursor" for no cursor at all, so it never leaves
            // the branch and the owner never sees it. On the cloud that was
            // thirty-three lines a day, invisible, with nothing reporting a problem.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.Audit.RecordAsync("a.one", "hms_patients", "p1", "user-1", "clerk");
            await fixture.Audit.RecordAsync("a.two", "hms_patients", "p2", "user-1", "clerk");

            var revs = await fixture.Database.QueryAsync(
                "SELECT rev FROM hms_audit_log ORDER BY rev ASC");

            Assert.Equal(2, revs.Count);
            Assert.True(revs[0].Field<long>("rev") > 0, "An audit line with rev 0 can never synchronise.");
            Assert.True(
                revs[1].Field<long>("rev") > revs[0].Field<long>("rev"),
                "Each line takes its own revision, so a pull page cannot cut between them.");
        });
    }

    /// <summary>Three awaits between the ledger and the write, on purpose.</summary>
    private static async Task ThreeFramesDownAsync(Fixture fixture)
    {
        await Task.Yield();

        await TwoFramesDownAsync(fixture).ConfigureAwait(false);
    }

    private static async Task TwoFramesDownAsync(Fixture fixture)
    {
        await Task.Yield();

        await InsertPatientAsync(fixture, "A-4", "Deep Write").ConfigureAwait(false);
    }

    private static Task InsertPatientAsync(Fixture fixture, string number, string name) =>
        fixture.Work.WriteAsync("tester", stamp =>
            fixture.Database.ExecuteAsync(
                "INSERT INTO hms_patients (id, patient_no, full_name, branch_id, rev, device_id, "
                + "is_voided, created_at, updated_at) VALUES (:id, :no, :name, :branch, :rev, 'test', "
                + "0, :at, :at)",
                new Dictionary<string, object?>
                {
                    ["id"] = UnitOfWork.NewId(),
                    ["no"] = number,
                    ["name"] = name,
                    ["branch"] = stamp.BranchId,
                    ["rev"] = stamp.Rev,
                    ["at"] = stamp.At,
                }));
}
