using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hospital.Sync.Application;
using Hospital.Sync.Domain;
using Hospital.Sync.Infrastructure;

namespace Hospital.Tests.Unit;

/// <summary>
/// What a branch replica refuses to hold, and refuses to say.
/// </summary>
public static class RedactionTests
{
    private const string RealHash = "$2y$12$usesomesillystringfore7hnbRJHxXVLeakoG8K30oukPsA.ztMG";

    public static void Register(TestRegistry tests)
    {
        tests.Add("redaction", "a password hash sent by the cloud never lands", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Service(fixture);

            await service.ReceiveAsync(
                new Dictionary<string, List<Dictionary<string, object?>>>
                {
                    ["hms_users"] =
                    [
                        new()
                        {
                            ["id"] = "user-1",
                            ["username"] = "grace",
                            ["password_hash"] = RealHash,
                            ["full_name"] = "Grace Nankya",
                            ["is_active"] = 1L,
                            ["failed_attempts"] = 4L,
                            ["locked_until"] = "2026-01-02 03:14:05",
                            ["must_change_password"] = 0L,
                            ["created_at"] = "2026-01-01 00:00:00",
                            ["updated_at"] = "2026-01-01 00:00:00",
                        },
                    ],
                },
                fromCloud: true);

            // THE ROW ARRIVED — this is a redaction, not a rejection. The branch
            // needs to know who its staff are; it does not need their passwords.
            Assert.Equal("grace", await fixture.ValueOfAsync("hms_users", "user-1", "username"));
            Assert.Equal("Grace Nankya", await fixture.ValueOfAsync("hms_users", "user-1", "full_name"));

            Assert.Equal("", await fixture.ValueOfAsync("hms_users", "user-1", "password_hash"));
            Assert.Null(await fixture.ValueOfAsync("hms_users", "user-1", "locked_until"));

            // THE LOCKOUT COUNTER GOES TOO. A branch cannot count an attempt and
            // cannot lock an account — every attempt is made against the cloud —
            // so a copy here is a number that is always stale and reads as though
            // it meant something.
            Assert.Equal(
                0,
                await fixture.Database.ScalarAsync<int>(
                    "SELECT failed_attempts FROM hms_users WHERE id = 'user-1'"));
        });

        tests.Add("redaction", "a hash already on disk is scrubbed by the next pull", async () =>
        {
            // THE UPGRADE PATH. A node that ran an earlier build has real hashes
            // in its table; a redaction that only touched columns the cloud
            // happened to send would leave them there for ever.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync(
                "hms_users", "user-1", 1, "2026-01-01 00:00:00",
                ("username", "grace"), ("password_hash", RealHash), ("full_name", "Grace"), ("is_active", 1));

            Assert.Equal(RealHash, await fixture.ValueOfAsync("hms_users", "user-1", "password_hash"));

            await Service(fixture).ReceiveAsync(
                new Dictionary<string, List<Dictionary<string, object?>>>
                {
                    // NOT EVEN MENTIONING password_hash — the cloud could stop
                    // sending it and the hole would still have to be closed.
                    ["hms_users"] =
                    [
                        new()
                        {
                            ["id"] = "user-1",
                            ["username"] = "grace",
                            ["full_name"] = "Grace Nankya",
                            ["is_active"] = 1L,
                            ["updated_at"] = "2026-02-01 00:00:00",
                        },
                    ],
                },
                fromCloud: true);

            Assert.Equal("", await fixture.ValueOfAsync("hms_users", "user-1", "password_hash"));
        });

        tests.Add("redaction", "a redacted table is never pushed, and never counted as waiting", async () =>
        {
            // THE PAIRING THAT MATTERS MOST. A redacted hms_users row is no
            // longer the whole truth about that user, and the cloud settles a
            // shared-table collision from a branch by comparing updated_at as a
            // string — so a redacted row with a newer stamp would WIN and
            // overwrite the real bcrypt hash with the empty one, locking every
            // member of staff out of the system from a node that was only trying
            // to be tidy.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync(
                "hms_users", "user-1", 7, "2026-02-01 00:00:00",
                ("username", "grace"), ("password_hash", ""), ("full_name", "Grace"), ("is_active", 1));

            await fixture.SeedAsync(
                "hms_user_roles", "role-1", 7, "2026-02-01 00:00:00",
                ("user_id", "user-1"), ("role", "nurse"));

            await fixture.SeedAsync(
                "hms_patients", "pat-1", 8, "2026-02-01 00:00:00",
                ("patient_no", "RS-P-000001"), ("full_name", "Awa Mugisha"));

            var repository = new SyncRepository(fixture.Database);
            var batch = await repository.ChangesSinceAsync(fixture.BranchId, 0, 500);

            Assert.False(batch.Rows.ContainsKey("hms_users"), "A user row was put in a push page.");
            Assert.False(batch.Rows.ContainsKey("hms_user_roles"), "A role row was put in a push page.");
            Assert.True(batch.Rows.ContainsKey("hms_patients"), "The patient should still be sent.");

            // AND THE WAITING COUNT AGREES. Counting a table that can never be
            // sent would report records waiting that no exchange can ever clear,
            // and SYNC-9's "records waiting" is the number an operator watches to
            // decide whether sync is working at all.
            Assert.Equal(1, await repository.PendingCountAsync(fixture.BranchId, 0));
        });

        tests.Add("redaction", "the outbound list is the catalogue minus the owner-only tables, in order", async () =>
        {
            await Task.CompletedTask;

            Assert.Equal(
                SyncCatalogue.All.Count - SyncRedaction.OwnerOnly.Count,
                SyncRedaction.Outbound.Count);

            foreach (var table in SyncRedaction.OwnerOnly)
            {
                Assert.True(SyncCatalogue.IsSynced(table), $"{table} must still be a synced table.");
                Assert.True(SyncRedaction.IsOwnerOnly(table), $"{table} must be owner-only.");
                Assert.False(SyncRedaction.Outbound.Contains(table), $"{table} must not be outbound.");
            }

            // ORDER IS A CORRECTNESS PROPERTY, inherited from the catalogue:
            // parents before children, so a receiver walking the batch in order
            // can report a genuinely orphaned row instead of creating one.
            var expected = SyncCatalogue.All.Where(t => !SyncRedaction.IsOwnerOnly(t)).ToList();

            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i], SyncRedaction.Outbound[i]);
            }
        });

        tests.Add("redaction", "a table with nothing to strip is left exactly as it arrived", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var result = await Service(fixture).ReceiveAsync(
                new Dictionary<string, List<Dictionary<string, object?>>>
                {
                    ["hms_medicines"] =
                    [
                        new()
                        {
                            ["id"] = "med-1",
                            ["name"] = "Amoxicillin",
                            ["unit"] = "tablet",
                            ["created_at"] = "2026-01-01 00:00:00",
                            ["updated_at"] = "2026-01-01 00:00:00",
                        },
                    ],
                },
                fromCloud: true);

            // ASSERTED BEFORE THE VALUE IS READ. ReceiveAsync collects a bad row
            // into Rejected rather than killing the batch — correct in production,
            // and in a test it turns "the row never arrived" into a silently
            // missing column instead of a message naming the problem.
            Assert.Equal(0, result.Rejected.Count);

            Assert.Equal("Amoxicillin", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));
            Assert.False(SyncRedaction.Redacts("hms_medicines"), "Medicines must not be redacted.");
        });

        tests.Add("redaction", "a table this node does not know is REFUSED, not dropped in silence", async () =>
        {
            // The cloud grows faster than this node does, so a page arriving
            // with a table this release has never heard of is the ordinary case
            // during a rollout, not a corrupt message.
            //
            // THE EXAMPLE IS A NAME NO RELEASE WILL EVER CARRY, and deliberately
            // so. This test used `hms_theatre_cases` until 2026-12-15, when the
            // node took on the seven December department modules and that table
            // became one it knows — at which point this test still passed but had
            // stopped testing an UNKNOWN table at all. A fictional name cannot
            // catch up with the catalogue.
            //
            // It must still be impossible for it to pass UNREMARKED. The applier
            // walks the catalogue and picks out what it knows, so an unknown
            // table was never looked at at all: no error, no count, nothing in
            // hms_sync_rejects — and the pull cursor moved past it regardless,
            // which makes the omission permanent rather than temporary.
            //
            // One line per table, carrying the count. Not one per row: a page
            // holds hundreds and the administrator needs the fact, not the pile.
            await using var fixture = await Fixture.CreateAsync();

            const string Unknown = "hms_not_in_this_release";
            Assert.True(
                !SyncCatalogue.All.Contains(Unknown),
                $"{Unknown} must not be a table the catalogue knows, or this "
                    + "test proves nothing.");

            var result = await Service(fixture).ReceiveAsync(
                new Dictionary<string, List<Dictionary<string, object?>>>
                {
                    ["hms_medicines"] =
                    [
                        new()
                        {
                            ["id"] = "med-2",
                            ["name"] = "Ibuprofen",
                            ["unit"] = "tablet",
                            ["created_at"] = "2026-01-01 00:00:00",
                            ["updated_at"] = "2026-01-01 00:00:00",
                        },
                    ],
                    [Unknown] =
                    [
                        new() { ["id"] = "case-1", ["updated_at"] = "2026-01-01 00:00:00" },
                        new() { ["id"] = "case-2", ["updated_at"] = "2026-01-01 00:00:00" },
                    ],
                },
                fromCloud: true);

            Assert.Equal(1, result.Rejected.Count);
            Assert.Equal(Unknown, result.Rejected[0].Table ?? "");
            Assert.Equal(SyncRejection.Pull, result.Rejected[0].Direction);

            Assert.True(
                result.Rejected[0].Reason.Contains("2 row(s)", StringComparison.Ordinal),
                $"The refusal should say how many rows were lost; it said: {result.Rejected[0].Reason}");

            // THE REST OF THE PAGE STILL LANDS. An unknown table is a gap, not a
            // reason to refuse the medicines that arrived beside it.
            Assert.Equal("Ibuprofen", await fixture.ValueOfAsync("hms_medicines", "med-2", "name"));
        });
    }

    private static SyncService Service(Fixture fixture) =>
        new(
            new SyncRepository(fixture.Database),
            fixture.Database,
            fixture.Clock,
            new SyncSettings
            {
                BranchId = fixture.BranchId,
                BranchCode = "RS",
                BatchSize = 500,
            });
}
