using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hospital.Data;
using Hospital.Sync.Domain;
using Hospital.Sync.Infrastructure;

namespace Hospital.Tests.Unit;

/// <summary>
/// The rules SRS 7 states, as behaviour rather than prose.
/// </summary>
public static class SyncTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("sync", "a page is whole revisions, never a row window", async () =>
        {
            // THE TRAP THIS WHOLE ALGORITHM IS SHAPED AROUND.
            //
            // A push sends a page and then advances `pushed_through` to the page's
            // `Through`. A page built by walking table after table until a row
            // budget runs out CANNOT honour that: fill the budget on
            // hms_medicines and the loop stops before it ever looks at hms_bills —
            // yet `Through` has moved past the highest medicine revision taken, so
            // every bill at or below it is skipped FOR EVER. Nothing reports it;
            // the branch simply never sends those bills again.
            //
            // So: three revisions, each touching BOTH tables, and a budget that
            // cannot hold all six rows. Whatever comes back must be whole
            // revisions — if revision 2 is in the page at all, both of its rows
            // are.
            await using var fixture = await Fixture.CreateAsync();

            for (var rev = 1; rev <= 3; rev++)
            {
                await fixture.SeedAsync("hms_medicines", $"med-{rev}", rev, Stamp(rev),
                    ("name", $"Medicine {rev}"), ("unit", "tab"));

                await fixture.SeedAsync("hms_bills", $"bill-{rev}", rev, Stamp(rev),
                    ("bill_no", $"B-{rev}"), ("status", "open"));
            }

            var repository = new SyncRepository(fixture.Database);
            var batch = await repository.ChangesSinceAsync(fixture.BranchId, sinceRev: 0, limit: 2);

            Assert.True(batch.Count > 0, "The page came back empty with six rows waiting.");
            Assert.True(batch.HasMore, "Six rows cannot fit a budget of two; HasMore should say so.");

            // Every revision present must be present IN FULL, on both tables.
            var revisions = Revisions(batch);

            foreach (var rev in revisions)
            {
                Assert.Equal(
                    2,
                    RowsAtRevision(batch, rev),
                    $"Revision {rev} was shipped in part — {RowsAtRevision(batch, rev)} of its 2 rows.");
            }

            // And the cursor must not have moved past a revision that was not
            // shipped. This is the assertion that would have caught the bug.
            Assert.Equal(
                revisions.Max(),
                batch.Through,
                "Through moved past the last revision actually included.");

            // A second page, from where the first ended, finishes the job and
            // loses nothing.
            var second = await repository.ChangesSinceAsync(fixture.BranchId, batch.Through, limit: 10);

            Assert.Equal(6, batch.Count + second.Count);
            Assert.Equal(3L, second.Through);
            Assert.False(second.HasMore);
        });

        tests.Add("sync", "a page always carries at least one revision, even over budget", async () =>
        {
            // THE LIVELOCK THE SAME RULE CREATES, and the reason the first
            // revision is taken whatever it costs. One act that wrote 400 rows
            // under a budget of 500 is fine; one that wrote 900 would be refused
            // by every page for ever, and the branch would stop syncing entirely
            // while reporting no error at all.
            await using var fixture = await Fixture.CreateAsync();

            for (var i = 0; i < 5; i++)
            {
                await fixture.SeedAsync("hms_medicines", $"med-{i}", 1, Stamp(1),
                    ("name", $"Medicine {i}"), ("unit", "tab"));
            }

            var repository = new SyncRepository(fixture.Database);
            var batch = await repository.ChangesSinceAsync(fixture.BranchId, sinceRev: 0, limit: 1);

            Assert.Equal(5, batch.Count);
            Assert.Equal(1L, batch.Through);
        });

        tests.Add("sync", "on a shared table the owner's cloud edit wins, newer or not", async () =>
        {
            // SYNC-7, AND THE ASYMMETRY IS THE WHOLE POINT. "Shared setup data
            // (catalogs, prices, settings): last write wins, using server
            // timestamp, AND THE OWNER'S CLOUD EDIT WINS over a branch edit when
            // both changed the same record."
            //
            // Those are two rules, not one, and they apply in opposite
            // directions. Coming DOWN, the cloud is the owner and wins
            // unconditionally — a branch that re-priced a medicine locally does
            // not get to keep that price. Going UP, the timestamp decides, so a
            // branch cannot clobber an edit the owner made while it was offline.
            //
            // The same method serves both, and `fromCloud` is which side is
            // asking. Reading it as one symmetric last-write-wins rule — which is
            // what the first version of this test assumed — would let a branch's
            // stale local price survive the owner's correction for ever.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync("hms_medicines", "med-1", 7, "2026-03-03 12:00:00",
                ("name", "Local name"), ("unit", "tab"), ("sell_price", 500));

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "test", At("2026-04-04 00:00:00"), 8);

            // DOWN, with an OLDER timestamp. The owner still wins.
            var fromOwner = await repository.ApplyIncomingAsync(
                "hms_medicines",
                Incoming("med-1", "2026-01-01 00:00:00", ("name", "The owner's name")),
                stamp,
                fromCloud: true);

            Assert.Equal(ApplyOutcome.Updated, fromOwner);
            Assert.Equal("The owner's name", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));

            // UP, with an older timestamp: refused. This is the direction the
            // cloud's own receiver takes, exercised here because it is the same
            // code and the same catalogue.
            var staleFromBranch = await repository.ApplyIncomingAsync(
                "hms_medicines",
                Incoming("med-1", "2025-12-31 00:00:00", ("name", "A branch's stale name")),
                stamp,
                fromCloud: false);

            Assert.Equal(ApplyOutcome.Ignored, staleFromBranch);
            Assert.Equal("The owner's name", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));

            // UP, with a newer one: accepted.
            var freshFromBranch = await repository.ApplyIncomingAsync(
                "hms_medicines",
                Incoming("med-1", "2026-06-06 00:00:00", ("name", "A branch's newer name")),
                stamp,
                fromCloud: false);

            Assert.Equal(ApplyOutcome.Updated, freshFromBranch);
            Assert.Equal("A branch's newer name", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));
        });

        tests.Add("sync", "a row that arrived is never sent straight back", async () =>
        {
            // THE ECHO, and this is the test that would have caught it.
            //
            // Applying an incoming row used to stamp it with a fresh local
            // revision, which is precisely what ChangesSinceAsync selects on. So
            // every row pulled from the cloud joined the next push, the cloud
            // restamped it and sent it down again, and the two sides traded the
            // same rows for ever. Measured against a live cloud before the fix:
            // five exchanges, 161 pushed and 161 pulled each time, nothing
            // changed in the hospital, and `pendingRecords` stuck at 161 so the
            // console could never report an honest queue.
            //
            // Asserting the revision alone would be asserting the mechanism. The
            // assertion that matters is the BEHAVIOUR: ask for everything this
            // node owes, from the very beginning, and the row is not in it.
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "sync", At("2026-04-04 00:00:00"), 42);

            var arrived = await repository.ApplyIncomingAsync(
                "hms_medicines",
                Incoming("med-from-cloud", "2026-04-04 00:00:00", ("name", "Paracetamol"), ("unit", "tab")),
                stamp,
                fromCloud: true);

            Assert.Equal(ApplyOutcome.Inserted, arrived);

            var owed = await repository.ChangesSinceAsync(fixture.BranchId, sinceRev: 0, limit: 100);

            Assert.False(
                owed.Rows.TryGetValue("hms_medicines", out var rows) && rows.Count > 0,
                "A row pulled from the cloud was queued to be pushed straight back to it.");

            // AND IT STILL LEAVES WHEN SOMEBODY HERE CHANGES IT. The fix must not
            // turn into "rows from the cloud can never be edited at a branch":
            // an ordinary local write stamps a real revision and queues it.
            await fixture.SeedAsync("hms_medicines", "med-from-cloud", 43, "2026-05-05 00:00:00",
                ("name", "Paracetamol, re-priced here"), ("unit", "tab"));

            var afterLocalEdit = await repository.ChangesSinceAsync(fixture.BranchId, sinceRev: 0, limit: 100);

            Assert.True(
                afterLocalEdit.Rows.TryGetValue("hms_medicines", out var edited) && edited.Count == 1,
                "A row edited on this node after arriving from the cloud was not queued to be pushed.");
        });

        tests.Add("sync", "a transactional row is never settled by a timestamp", async () =>
        {
            // SYNC-6: "Transactional data is written only by its own branch, so
            // branches cannot conflict with each other." A bill has exactly one
            // author in the world, so there is nothing to resolve — and running
            // the timestamp rule on one would be worse than useless: a re-sent
            // batch after a clock skew would be silently dropped as "older".
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync("hms_bills", "bill-1", 3, "2026-03-03 12:00:00",
                ("bill_no", "B-1"), ("status", "open"), ("total", 1000));

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "test", At("2026-04-04 00:00:00"), 9);

            var older = await repository.ApplyIncomingAsync(
                "hms_bills",
                Incoming("bill-1", "2026-01-01 00:00:00", ("bill_no", "B-1"), ("status", "paid")),
                stamp,
                fromCloud: false);

            Assert.Equal(ApplyOutcome.Updated, older);
            Assert.Equal("paid", await fixture.ValueOfAsync("hms_bills", "bill-1", "status"));
        });

        tests.Add("sync", "the sender's revision is never stored", async () =>
        {
            // A pulled row must be invisible to the next PUSH, and this test had
            // the right reason and the wrong number. Keeping the cloud's `rev`
            // would put a row the cloud just sent back in the branch's own
            // outbound page — and since the two counters are unrelated numbers, a
            // cloud revision of 9000 arriving at a branch on revision 12 would
            // also carry `pushed_through` past everything the branch had not sent
            // yet. All still true.
            //
            // What it then asserted was that the row takes a fresh LOCAL
            // revision, and that is the echo: a fresh local revision is above
            // pushed_through by construction, so the row went back up on the very
            // next exchange. Nought is the answer — "in no outbound batch, and
            // owed to nobody" — and the behavioural half of this is pinned in
            // "a row that arrived is never sent straight back" above.
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "test", At("2026-04-04 00:00:00"), 42);

            await repository.ApplyIncomingAsync(
                "hms_medicines",
                Incoming("med-9", "2026-04-04 00:00:00", ("name", "Paracetamol"), ("unit", "tab"), ("rev", 9000L)),
                stamp,
                fromCloud: true);

            Assert.Equal(0L, await fixture.RevOfAsync("hms_medicines", "med-9"));
        });

        tests.Add("sync", "applying the same row twice changes nothing the second time", async () =>
        {
            // SYNC-5's idempotence. Row ids are born as UUIDs on the branch, so a
            // batch the cloud received but could not acknowledge — a dropped
            // connection after the write — is re-sent and lands as an update of
            // itself rather than a duplicate patient.
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "test", At("2026-04-04 00:00:00"), 5);
            var row = Incoming("med-7", "2026-04-04 00:00:00", ("name", "Amoxicillin"), ("unit", "cap"));

            var first = await repository.ApplyIncomingAsync("hms_medicines", row, stamp, fromCloud: true);
            var again = await repository.ApplyIncomingAsync("hms_medicines", row, stamp, fromCloud: true);

            Assert.Equal(ApplyOutcome.Inserted, first);
            Assert.Equal(1, await fixture.CountAsync("hms_medicines"));

            // The second is an Update, not an Insert and not a failure: same
            // updated_at, so owner-wins allows it through as a no-op rewrite.
            Assert.True(
                again is ApplyOutcome.Updated or ApplyOutcome.Ignored,
                $"A re-sent row came back as {again}.");

            Assert.Equal(1, await fixture.CountAsync("hms_medicines"));
        });

        tests.Add("sync", "the cursor moves only on a recorded success", async () =>
        {
            // SYNC-4's resumability. A failed exchange must leave the cursor
            // alone: it is the only record of what the peer actually took, and
            // advancing it on a failure is how a branch loses a day of bills.
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);

            await repository.RecordErrorAsync(fixture.BranchId, "the cloud did not answer in time");

            var afterFailure = await repository.StateAsync(fixture.BranchId);

            Assert.Equal(0L, afterFailure.PushedThrough);
            Assert.Equal("the cloud did not answer in time", afterFailure.LastError);

            await repository.RecordSuccessAsync(fixture.BranchId, "push", through: 17);

            var afterSuccess = await repository.StateAsync(fixture.BranchId);

            Assert.Equal(17L, afterSuccess.PushedThrough);
            Assert.Equal(0L, afterSuccess.PulledThrough);

            // THE ERROR IS CLEARED BY THE SUCCESS. A fault that has been fixed
            // must stop being reported, or the admin screen cries wolf for ever
            // and nobody reads it when it matters.
            Assert.Null(afterSuccess.LastError);
            Assert.NotNull(afterSuccess.LastSuccessAt);
        });

        tests.Add("sync", "a cursor never goes backwards, whatever the peer answers", async () =>
        {
            // THE REGRESSION. A peer with nothing new answers `through: 0`,
            // because that is what an empty page's cursor is. Written as a plain
            // assignment, that REWOUND this branch to zero — and the next
            // exchange re-pulled the entire cloud and re-pushed the entire
            // database, then did it again on every tick. The node looked
            // perfectly healthy and saturated the hospital's uplink.
            //
            // So the guarantee belongs in the UPDATE, not in the caller: a cursor
            // is a high-water mark.
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);

            await repository.RecordSuccessAsync(fixture.BranchId, "pull", through: 40);
            await repository.RecordSuccessAsync(fixture.BranchId, "push", through: 40);

            await repository.RecordSuccessAsync(fixture.BranchId, "pull", through: 0);
            await repository.RecordSuccessAsync(fixture.BranchId, "push", through: 7);

            var state = await repository.StateAsync(fixture.BranchId);

            Assert.Equal(40L, state.PulledThrough);
            Assert.Equal(40L, state.PushedThrough);
        });

        tests.Add("sync", "a table outside the catalogue is refused, not quietly skipped", async () =>
        {
            // A push names its tables and a push arrives over the network. The
            // name cannot be bound as a parameter, so it is checked against a
            // FIXED LIST before it is concatenated into SQL — membership, not a
            // pattern like "starts with hms_".
            await using var fixture = await Fixture.CreateAsync();

            var repository = new SyncRepository(fixture.Database);
            var stamp = WriteStamp.Of(fixture.BranchId, null, "test", At("2026-04-04 00:00:00"), 1);

            await Assert.ThrowsAsync<AlfacodeTeam.ServicePlatform.Exceptions.DomainException>(() =>
                repository.ApplyIncomingAsync(
                    "hms_sessions",
                    Incoming("s-1", "2026-04-04 00:00:00"),
                    stamp,
                    fromCloud: true));

            Assert.False(SyncCatalogue.IsSynced("hms_sessions"));
            Assert.False(SyncCatalogue.IsSynced("hms_number_sequences"));
            Assert.False(SyncCatalogue.IsSynced("hms_pos_carts"));
        });

        tests.Add("sync", "the catalogue lists shared tables before the transactional ones", async () =>
        {
            // Applied in order, a batch never lands a child before its parent:
            // the catalogues and users first, then patients, then visits, then
            // bills and their items. There are no foreign keys by design, so
            // nothing enforces it — which is exactly why the ORDER has to be the
            // thing that is right.
            var all = SyncCatalogue.All;

            Assert.True(
                all.ToList().IndexOf("hms_patients") < all.ToList().IndexOf("hms_visits"),
                "Patients must be applied before visits.");

            Assert.True(
                all.ToList().IndexOf("hms_bills") < all.ToList().IndexOf("hms_bill_items"),
                "A bill must be applied before its items.");

            Assert.True(
                all.ToList().IndexOf("hms_medicines") < all.ToList().IndexOf("hms_patients"),
                "Shared setup data comes before anything transactional.");

            // A TRIPWIRE, NOT A TRUTH. The real requirement is that this list
            // equals the cloud's, and nothing here can check that — the number
            // is here so that regenerating the catalogue is a deliberate act
            // with a test to update, rather than a silent change to what
            // crosses the wire. It went 76 -> 106 on 2026-12-15 when the seven
            // December department modules were taken on.
            Assert.Equal(106, all.Count);
        });
    }

    private static DateTimeOffset At(string stamp) =>
        DateTimeOffset.ParseExact(
            stamp,
            "yyyy-MM-dd HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal);

    private static string Stamp(int revision) =>
        LocalStore.Stamp(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(revision));

    private static Dictionary<string, object?> Incoming(
        string id,
        string updatedAt,
        params (string Column, object? Value)[] extra)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["created_at"] = updatedAt,
            ["updated_at"] = updatedAt,
            ["is_voided"] = 0L,
        };

        foreach (var (column, value) in extra)
        {
            row[column] = value;
        }

        return row;
    }

    private static List<long> Revisions(ChangeBatch batch)
    {
        var revisions = new SortedSet<long>();

        foreach (var rows in batch.Rows.Values)
        {
            foreach (var row in rows)
            {
                revisions.Add(Convert.ToInt64(row["rev"], System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return [.. revisions];
    }

    private static int RowsAtRevision(ChangeBatch batch, long revision)
    {
        var count = 0;

        foreach (var rows in batch.Rows.Values)
        {
            foreach (var row in rows)
            {
                if (Convert.ToInt64(row["rev"], System.Globalization.CultureInfo.InvariantCulture) == revision)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
