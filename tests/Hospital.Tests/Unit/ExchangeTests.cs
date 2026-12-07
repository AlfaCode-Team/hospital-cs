using System;
using System.Linq;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Sync.Application;
using Hospital.Sync.Infrastructure;

namespace Hospital.Tests.Unit;

/// <summary>
/// A whole exchange, against a cloud that is a message handler.
/// </summary>
public static class ExchangeTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("exchange", "a push sends the branch's rows and then advances the cursor", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync("hms_patients", "pat-1", 1, "2026-01-01 00:01:00",
                ("patient_no", "RS-P-000001"), ("full_name", "Awa Mugisha"));

            await fixture.SeedAsync("hms_visits", "vis-1", 2, "2026-01-01 00:02:00",
                ("visit_no", "RS-V-000001"), ("patient_id", "pat-1"), ("status", "triage"), ("type", "outpatient"));

            var cloud = new FakeCloud();
            var service = Service(fixture, cloud);

            var outcome = await service.SyncNowAsync();

            Assert.True(outcome.Succeeded, "The exchange reported: " + string.Join(" | ", outcome.Errors));
            Assert.Equal(2, outcome.Pushed);

            // THE KEY WAS SENT. SYNC-10 is the only thing standing between this
            // endpoint and anybody on the internet, and a client that forgets the
            // header gets a 401 from the real cloud — which looks exactly like a
            // wrong key.
            Assert.Equal("test-key", cloud.SeenKey);

            var page = cloud.Pushed.Single();

            Assert.True(page.ContainsKey("hms_patients"), "The patient was not in the page.");
            Assert.True(page.ContainsKey("hms_visits"), "The visit was not in the page.");

            // Parents first, so the cloud can refuse a genuinely orphaned row
            // rather than create one.
            Assert.True(
                page.Keys.ToList().IndexOf("hms_patients") < page.Keys.ToList().IndexOf("hms_visits"),
                "The page must list patients before visits.");

            var state = await new SyncRepository(fixture.Database).StateAsync(fixture.BranchId);

            Assert.Equal(2L, state.PushedThrough);
            Assert.NotNull(state.LastSuccessAt);
            Assert.Null(state.LastError);

            // Nothing is waiting any more, so a second exchange sends nothing.
            var second = await service.SyncNowAsync();

            Assert.Equal(0, second.Pushed);
            Assert.Equal(1, cloud.PushCalls);
        });

        tests.Add("exchange", "a failed push leaves the cursor where it was", async () =>
        {
            // SYNC-4. The cursor is the only record of what the cloud actually
            // took; advancing it on a failure is how a branch loses a day of
            // bills, and nothing would ever report it.
            await using var fixture = await Fixture.CreateAsync();

            await fixture.SeedAsync("hms_patients", "pat-1", 1, "2026-01-01 00:01:00",
                ("patient_no", "RS-P-000001"), ("full_name", "Awa Mugisha"));

            var cloud = new FakeCloud { FailWith = System.Net.HttpStatusCode.ServiceUnavailable };
            var service = Service(fixture, cloud);

            var outcome = await service.SyncNowAsync();

            Assert.False(outcome.Succeeded, "A 503 from the cloud must be reported as a failure.");
            Assert.Equal(0, outcome.Pushed);

            var state = await new SyncRepository(fixture.Database).StateAsync(fixture.BranchId);

            Assert.Equal(0L, state.PushedThrough);
            Assert.NotNull(state.LastError);

            // AND THE ROW IS STILL WAITING. That is the test: offline is not a
            // state this node loses data in.
            var status = await service.StatusAsync();

            Assert.Equal(1, status.PendingRecords);
        });

        tests.Add("exchange", "a 401 is reported as the key being wrong, not as a generic failure", async () =>
        {
            // The one failure an operator can actually fix, and the one that is
            // indistinguishable from "the cloud is down" unless it is named.
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud { FailWith = System.Net.HttpStatusCode.Unauthorized };
            var outcome = await Service(fixture, cloud).SyncNowAsync();

            Assert.False(outcome.Succeeded);
            Assert.Contains(string.Join(" | ", outcome.Errors).ToLowerInvariant(), "key");
        });

        tests.Add("exchange", "a pull applies the cloud's rows and advances the pull cursor", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud().AnswerPullWith(
                """
                {
                  "rows": {
                    "hms_medicines": [
                      { "id": "med-1", "name": "Paracetamol 500mg", "unit": "tab", "sell_price": 200,
                        "rev": 9000, "is_voided": 0,
                        "created_at": "2026-02-02 00:00:00", "updated_at": "2026-02-02 00:00:00" }
                    ]
                  },
                  "through": 31,
                  "count": 1,
                  "hasMore": false
                }
                """);

            var service = Service(fixture, cloud);
            var outcome = await service.SyncNowAsync();

            Assert.True(outcome.Succeeded, "The exchange reported: " + string.Join(" | ", outcome.Errors));
            Assert.Equal(1, outcome.Pulled);
            Assert.Equal("Paracetamol 500mg", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));

            // THE CLOUD'S REVISION DID NOT COME WITH IT. 9000 is a number in the
            // cloud's counter, unrelated to this branch's; keeping it would put
            // the row in the branch's next outbound page and carry the push
            // cursor past everything the branch had not sent.
            Assert.True(
                await fixture.RevOfAsync("hms_medicines", "med-1") < 9000,
                "A pulled row kept the cloud's revision.");

            var state = await new SyncRepository(fixture.Database).StateAsync(fixture.BranchId);

            Assert.Equal(31L, state.PulledThrough);

            // The next pull resumes from there rather than from zero.
            await service.SyncNowAsync();

            Assert.Equal(2, cloud.PullCursors.Count);
            Assert.Equal(0L, cloud.PullCursors[0]);
            Assert.Equal(31L, cloud.PullCursors[1]);
        });

        tests.Add("exchange", "a drain keeps going while the cloud says there is more", async () =>
        {
            // SYNC-8's resumable batches, from the receiving side. Two pages, and
            // the second is asked for from where the first ended.
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud()
                .AnswerPullWith(
                    """
                    { "rows": { "hms_medicines": [ { "id": "med-1", "name": "First", "unit": "tab",
                        "is_voided": 0, "created_at": "2026-02-02 00:00:00", "updated_at": "2026-02-02 00:00:00" } ] },
                      "through": 10, "count": 1, "hasMore": true }
                    """)
                .AnswerPullWith(
                    """
                    { "rows": { "hms_medicines": [ { "id": "med-2", "name": "Second", "unit": "tab",
                        "is_voided": 0, "created_at": "2026-02-03 00:00:00", "updated_at": "2026-02-03 00:00:00" } ] },
                      "through": 20, "count": 1, "hasMore": false }
                    """);

            var outcome = await Service(fixture, cloud).DrainAsync();

            Assert.True(outcome.Succeeded, "The drain reported: " + string.Join(" | ", outcome.Errors));
            Assert.Equal(2, outcome.Pulled);
            Assert.False(outcome.HasMore);
            Assert.Equal(2, await fixture.CountAsync("hms_medicines"));
            Assert.Equal(20L, (await new SyncRepository(fixture.Database).StateAsync(fixture.BranchId)).PulledThrough);
        });

        tests.Add("exchange", "an unconfigured node refuses to dial rather than failing oddly", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = new SyncService(
                new SyncRepository(fixture.Database),
                fixture.Database,
                fixture.Clock,
                new SyncSettings { BranchId = fixture.BranchId, BranchCode = "RS" });

            // IT THROWS RATHER THAN RETURNING A FAILED OUTCOME, and that is the
            // right split: a failed EXCHANGE is a normal condition this node
            // records and carries on from, but being asked to sync with nothing
            // to sync to is a bad REQUEST. The error pipeline turns it into the
            // 422 the HTTP surface returns, with the two variable names in it.
            var refusal = await Assert.ThrowsAsync<ServiceException>(() => service.SyncNowAsync());

            Assert.Contains(refusal.Message, "HMS_SYNC_PEER_URL");

            // And the status says so plainly, so a screen can tell "not paired"
            // from "paired and broken".
            Assert.False((await service.StatusAsync()).PeerConfigured);
        });

        tests.Add("exchange", "a plain-http cloud is refused unless it is loopback and allowed", async () =>
        {
            // A sync key and a hospital's patient records over cleartext, and the
            // flag that permits it is scoped to loopback so switching it on in
            // production cannot help anybody.
            await using var fixture = await Fixture.CreateAsync();

            Assert.Throws<AlfacodeTeam.ServicePlatform.Exceptions.GatewayException>(
                () => new CloudPeer("http://cloud.example.com", "k"));
            Assert.Throws<AlfacodeTeam.ServicePlatform.Exceptions.GatewayException>(
                () => new CloudPeer("http://cloud.example.com", "k", allowInsecure: true));

            // Loopback with the flag: allowed, for a development cloud.
            _ = new CloudPeer("http://127.0.0.1:8080", "k", allowInsecure: true);

            await Task.CompletedTask;
        });
    }

    private static SyncService Service(Fixture fixture, FakeCloud cloud) =>
        new(
            new SyncRepository(fixture.Database),
            fixture.Database,
            fixture.Clock,
            new SyncSettings
            {
                BranchId = fixture.BranchId,
                BranchCode = "RS",
                PeerUrl = "https://cloud.example.com",
                Key = "test-key",
                BatchSize = 500,
            },
            logger: null,

            // The handler is NOT disposed with the peer — see FakeCloud.Keeping().
            peerFactory: () => new CloudPeer("https://cloud.example.com", "test-key", handler: cloud.Keeping()));
}
