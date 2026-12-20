using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Access.Application;
using Hospital.Access.Api.Contracts;
using Hospital.Access.Infrastructure;
using Hospital.Access.Infrastructure.Controllers;
using Hospital.Access.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Sync.Application;
using Hospital.Sync.Infrastructure;

namespace Hospital.Tests.Unit;

/// <summary>
/// Signing in, which always goes to the cloud, and the session that does not.
/// </summary>
/// <remarks>
/// THE TWO CLAIMS THESE TESTS EXIST TO PROVE, because both are the kind that
/// reads as true in the code and can be false in the running thing:
///
///   1. A password is NEVER checked locally. Not when the cloud refuses, not when
///      the cloud is unreachable, and not when a matching user row with a real
///      hash is sitting in the local table.
///   2. A SESSION outlives the connection. Sign-in needs the internet; the shift
///      that follows does not.
/// </remarks>
public static class AccessTests
{
    /// <summary>A real bcrypt hash shape, planted locally to prove it is never consulted.</summary>
    private const string PlantedHash = "$2y$12$usesomesillystringfore7hnbRJHxXVLeakoG8K30oukPsA.ztMG";

    public static void Register(TestRegistry tests)
    {
        tests.Add("access", "an unpaired node refuses every sign-in rather than checking locally", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // A PERFECTLY GOOD LOCAL USER ROW, hash and all. If anything here ever
            // grows a local fallback, this is the test that catches it.
            await PlantUserAsync(fixture, "user-1", "grace");

            var cloud = new FakeCloud();
            var service = Access(fixture, cloud, peerUrl: "");

            var failure = await Assert.ThrowsAsync<ServiceException>(() =>
                service.LoginAsync(new LoginRequest { Username = "grace", Password = "correct-horse" }));

            Assert.Equal("access.peer.unconfigured", failure.Code);
            Assert.Equal(0, cloud.LoginCalls);
            Assert.Equal(0, await fixture.CountAsync("hms_sessions"));
        });

        tests.Add("access", "the password goes to the cloud and the cloud alone decides", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();

            var result = await Access(fixture, cloud)
                .LoginAsync(new LoginRequest { Username = "Grace", Password = "correct-horse" });

            // IT ACTUALLY ASKED. Not "it returned the right answer" — the fake
            // records the credential it was handed, which is the only direct
            // evidence that no local shortcut was taken.
            Assert.Equal(1, cloud.LoginCalls);
            Assert.Equal("Grace", cloud.SeenUsername);
            Assert.Equal("correct-horse", cloud.SeenPassword);

            Assert.Equal("user-1", result.User.UserId);
            Assert.Equal("Grace Nankya", result.User.FullName);
            Assert.True(result.User.Roles.Contains("nurse"), "The cloud's roles did not come through.");

            // The settings and the branch row ride along, so a console can draw
            // itself without a second round trip.
            Assert.True(result.Settings.ContainsKey("currency"), "The cloud's settings were dropped.");
            Assert.NotNull(result.Branch);
        });

        tests.Add("access", "a user row created by a sign-in carries no password hash", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await Access(fixture, new FakeCloud())
                .LoginAsync(new LoginRequest { Username = "grace", Password = "correct-horse" });

            // THE COLUMN IS NOT NULL IN THIS SCHEMA, so "absent" has to mean the
            // empty string — which no bcrypt comparison can ever match.
            Assert.Equal("", await fixture.ValueOfAsync("hms_users", "user-1", "password_hash"));

            var hashes = await fixture.Database.ScalarAsync<int>(
                "SELECT COUNT(*) FROM hms_users WHERE password_hash <> ''");

            Assert.Equal(0, hashes);
        });

        tests.Add("access", "a wrong password is refused in the cloud's own words", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await PlantUserAsync(fixture, "user-1", "grace");

            var cloud = new FakeCloud
            {
                LoginAnswer = (
                    HttpStatusCode.Unauthorized,
                    """{"error":{"code":"security.unauthenticated","message":"That username and password do not match."}}"""),
            };

            var failure = await Assert.ThrowsAsync<SecurityException>(() =>
                Access(fixture, cloud).LoginAsync(
                    new LoginRequest { Username = "grace", Password = "wrong" }));

            // THE CLOUD'S SENTENCE, NOT A LOCAL REWORDING. It deliberately does
            // not say which half was wrong, so that the login box cannot be used
            // as a staff directory; writing our own message here would either
            // leak that or replace a careful one with a worse one.
            Assert.Contains(failure.Message, "do not match");

            // 401, not 403 — the client must route to sign-in, not show "you
            // cannot do that".
            Assert.Equal(AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Unauthenticated, failure.Status);

            Assert.Equal(0, await fixture.CountAsync("hms_sessions"));
        });

        tests.Add("access", "an unreachable cloud says sign-in needs the internet", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            await PlantUserAsync(fixture, "user-1", "grace");

            var cloud = new FakeCloud { Unreachable = true };

            var failure = await Assert.ThrowsAsync<ServiceException>(() =>
                Access(fixture, cloud).LoginAsync(
                    new LoginRequest { Username = "grace", Password = "correct-horse" }));

            Assert.Equal("access.login.offline", failure.Code);

            // THE MESSAGE A PERSON READS. A GatewayException would have been the
            // tidy layering choice and would have shown "A service this needs is
            // not responding" — true, useless, and not what the person at the
            // keyboard needs to be told.
            Assert.Contains(failure.PublicMessage.ToLowerInvariant(), "internet");
            Assert.False(
                failure.PublicMessage.Contains("A service this needs", StringComparison.Ordinal),
                "The generic gateway sentence reached the user.");

            // 503, so the client retries rather than clearing the password box as
            // though it were wrong.
            Assert.Equal(AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Unavailable, failure.Status);

            Assert.Equal(0, await fixture.CountAsync("hms_sessions"));
        });

        tests.Add("access", "the session token is stored as a digest and never as itself", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud { Token = new string('b', 64) };

            var result = await Access(fixture, cloud)
                .LoginAsync(new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.Equal(cloud.Token, result.Token);

            var stored = await fixture.Database.ScalarAsync<string>("SELECT token_hash FROM hms_sessions");

            Assert.Equal(SessionRepository.Digest(cloud.Token), stored);

            // AND THE TOKEN ITSELF IS NOWHERE. A copy of this branch's database
            // must not be a set of live logins — the branch machine is the one in
            // a back office that can be carried out of the building.
            var leaked = await fixture.Database.ScalarAsync<int>(
                "SELECT COUNT(*) FROM hms_sessions WHERE token_hash = :token",
                new Dictionary<string, object?> { ["token"] = cloud.Token });

            Assert.Equal(0, leaked);
        });

        tests.Add("access", "a session keeps working after the line goes down", async () =>
        {
            // THE HEADLINE. Sign-in needs the internet; the shift that follows
            // does not. SYNC-1 is the whole product and this is the test for it.
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();
            var service = Access(fixture, cloud);

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            // The hospital's line drops.
            cloud.Unreachable = true;

            var user = await service.ResolveAsync(result.Token);

            Assert.NotNull(user);
            Assert.Equal("user-1", user!.UserId);
            Assert.Equal("Grace Nankya", user.FullName);

            // AND NOTHING WAS DIALLED to answer it.
            Assert.Equal(1, cloud.LoginCalls);
        });

        tests.Add("access", "a session that has idled past its window stops resolving", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud(), idleMinutes: 15);

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            fixture.Clock.Advance(TimeSpan.FromMinutes(14));
            Assert.NotNull(await service.ResolveAsync(result.Token));

            // THE WINDOW SLID on that resolve, so another fourteen minutes is
            // still inside it — a user working steadily is never logged out
            // mid-sale.
            fixture.Clock.Advance(TimeSpan.FromMinutes(14));
            Assert.NotNull(await service.ResolveAsync(result.Token));

            // And a user who walked away is.
            fixture.Clock.Advance(TimeSpan.FromMinutes(16));
            Assert.Null(await service.ResolveAsync(result.Token));
        });

        /*
         * THE ONE THAT MAKES THE TIMEOUT REAL.
         *
         * The window above slides on every resolve, which is right for a person
         * working — and was wrong for the console, which polls its queue tiles
         * and its sync chip every twenty seconds whether anybody is there or
         * not. A reception terminal left open at the end of a shift was signed
         * in until somebody closed the browser, so the fifteen-minute sign-out
         * only ever fired on a machine that had been switched off.
         *
         * This runs the real poll: forty-eight ticks, twenty seconds apart,
         * every one of them answered. The session must still end on time.
         */
        tests.Add("access", "polling cannot hold a session open past its window", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud(), idleMinutes: 15);

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            // Fourteen minutes of it, and every tick is ANSWERED: a poll is not
            // refused, it simply does not count.
            for (var tick = 0; tick < 42; tick++)
            {
                fixture.Clock.Advance(TimeSpan.FromSeconds(20));

                Assert.NotNull(await service.ResolveAsync(result.Token, slide: false));
            }

            // Two minutes more of the same, and the window has gone past.
            for (var tick = 0; tick < 6; tick++)
            {
                fixture.Clock.Advance(TimeSpan.FromSeconds(20));

                await service.ResolveAsync(result.Token, slide: false);
            }

            // The person who walked away is signed out, not still signed in.
            Assert.Null(await service.ResolveAsync(result.Token, slide: false));
            Assert.Null(await service.ResolveAsync(result.Token));
        });

        tests.Add("access", "a poll leaves the session row exactly as it found it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud(), idleMinutes: 15);

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            var before = await WindowAsync(fixture);

            // Well past the one-minute touch throttle, so a slide WOULD write.
            fixture.Clock.Advance(TimeSpan.FromMinutes(5));

            Assert.NotNull(await service.ResolveAsync(result.Token, slide: false));
            Assert.Equal(before, await WindowAsync(fixture));

            // The same call without the declaration moves it, which is the half
            // that proves the test above is measuring something.
            Assert.NotNull(await service.ResolveAsync(result.Token));
            Assert.True(
                await WindowAsync(fixture) != before,
                "an interactive request did not slide the idle window.");
        });

        /*
         * THE HEADER IS READ WHERE THE REQUEST ARRIVES, NOT WHERE IT IS SERVED.
         * `HospitalApi` turns `X-Hms-Activity: poll` into this flag on the
         * payload and the controller is the only thing that acts on it, so a
         * controller that ignored the flag would make the whole chain a no-op.
         */
        tests.Add("access", "a request that declares itself background does not slide", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud(), idleMinutes: 15);
            var controller = new AccessController(service);

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            var before = await WindowAsync(fixture);

            fixture.Clock.Advance(TimeSpan.FromMinutes(5));

            var polled = await controller.Resolve(
                new SessionToken { Token = result.Token, Background = true },
                CancellationToken.None);

            Assert.True(polled.IsSuccess, "a poll was refused rather than answered.");
            Assert.Equal(before, await WindowAsync(fixture));

            var asked = await controller.Resolve(
                new SessionToken { Token = result.Token },
                CancellationToken.None);

            Assert.True(asked.IsSuccess, "an interactive resolve was refused.");
            Assert.True(
                await WindowAsync(fixture) != before,
                "an interactive request through the controller did not slide the window.");
        });

        tests.Add("access", "a user deactivated in the cloud stops resolving at once", async () =>
        {
            // NOBODY HAS TO END THE SESSION. The deactivation arrives as an
            // ordinary synchronised row, and the next request it touches fails —
            // which is the only behaviour that makes "remove a leaver in the
            // cloud" mean anything at a branch.
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud());

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.NotNull(await service.ResolveAsync(result.Token));

            await fixture.Database.ExecuteAsync("UPDATE hms_users SET is_active = 0 WHERE id = 'user-1'");

            Assert.Null(await service.ResolveAsync(result.Token));
        });

        tests.Add("access", "signing out ends the session, and twice is not an error", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud());

            var result = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            await service.LogoutAsync(result.Token);
            Assert.Null(await service.ResolveAsync(result.Token));

            await service.LogoutAsync(result.Token);
            await service.LogoutAsync("not-a-token");
        });

        tests.Add("access", "a role revoked in the cloud is gone, not merged", async () =>
        {
            // THE ONE DIRECTION AN ACCESS LIST MUST NEVER FAIL IN. Merging would
            // leave a revoked role in place for as long as the row survived.
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();
            var service = Access(fixture, cloud);

            var first = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.Equal(2, first.User.Roles.Count);

            // The cloud takes the second role away.
            cloud.LoginAnswer = (
                HttpStatusCode.OK,
                """
                {"token":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                 "expiresAt":"2026-01-02 03:19:05",
                 "user":{"userId":"user-1","username":"grace","fullName":"Grace Nankya",
                         "branchId":"branch-1","branchCode":"RS","roles":["nurse"],
                         "mustChangePassword":false},
                 "settings":{},"branch":{}}
                """);

            var second = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.Equal(1, second.User.Roles.Count);

            var resolved = await service.ResolveAsync(second.Token);

            Assert.NotNull(resolved);
            Assert.Equal(1, resolved!.Roles.Count);
            Assert.Equal("nurse", resolved.Roles[0]);
            Assert.Equal(1, await fixture.CountAsync("hms_user_roles"));
        });

        tests.Add("access", "a first sign-in downloads the branch before it returns", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();

            cloud.AnswerPullWith(
                """
                {"rows":{"hms_medicines":[
                   {"id":"med-1","name":"Amoxicillin","unit":"tablet","created_at":"2026-01-01 00:00:00","updated_at":"2026-01-01 00:00:00","rev":9}]},
                 "through":9,"count":1,"hasMore":false}
                """);

            var result = await Access(fixture, cloud)
                .LoginAsync(new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.True(result.Sync.WasFirstSync, "A node that has never pulled must report a first sync.");
            Assert.Equal(1, result.Sync.Pulled);
            Assert.Equal(0, result.Sync.Errors.Count);

            // THE DATA IS HERE, not merely promised. A console signed in against
            // eighty empty tables cannot register a patient.
            Assert.Equal("Amoxicillin", await fixture.ValueOfAsync("hms_medicines", "med-1", "name"));
        });

        tests.Add("access", "a failed first download fails the sign-in", async () =>
        {
            // A SIGN-IN THAT RETURNS A TOKEN AND NO DATA IS WORSE THAN A REFUSAL:
            // the console comes up and reports "no medicines configured" rather
            // than "the download did not happen".
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();
            var service = Access(fixture, cloud);

            // THE CREDENTIAL CHECK SUCCEEDS AND THEN THE SYNC LEG FAILS.
            // FakeCloud.FailWith governs the sync legs only, which is what lets
            // this test exist at all: the refusal has to come from hydration, and
            // a flag that failed the login too would have proved nothing.
            cloud.FailWith = HttpStatusCode.ServiceUnavailable;

            var failure = await Assert.ThrowsAsync<ServiceException>(() =>
                service.LoginAsync(new LoginRequest { Username = "grace", Password = "correct-horse" }));

            Assert.Equal("access.hydration.failed", failure.Code);

            // AND NO SESSION WAS LEFT BEHIND. A half-finished sign-in must not
            // leave a usable token.
            Assert.Equal(0, await fixture.CountAsync("hms_sessions"));
        });

        tests.Add("access", "a later sign-in tops up rather than re-downloading", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud();
            var service = Access(fixture, cloud);

            cloud.AnswerPullWith(
                """
                {"rows":{"hms_medicines":[
                   {"id":"med-1","name":"Amoxicillin","unit":"tablet","created_at":"2026-01-01 00:00:00","updated_at":"2026-01-01 00:00:00","rev":9}]},
                 "through":9,"count":1,"hasMore":false}
                """);

            var first = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.True(first.Sync.WasFirstSync);

            var second = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            // NOT A FIRST SYNC ANY MORE, and the cursor is what says so — not an
            // empty-table check, which would make a brand new hospital with no
            // medicines yet re-download nothing on every sign-in for ever.
            Assert.False(second.Sync.WasFirstSync);

            // AND IT ASKED FROM WHERE IT LEFT OFF.
            Assert.Equal(9L, cloud.PullCursors[^1]);

            // ONE SESSION, NOT TWO. This fake reuses its token, which is the
            // retried-sign-in case: the second one refreshed the first rather
            // than failing on the unique index.
            Assert.Equal(1, await fixture.CountAsync("hms_sessions"));
            Assert.NotNull(await service.ResolveAsync(second.Token));
        });

        tests.Add("access", "signing in with a token already on file refreshes that session", async () =>
        {
            // THE RETRIED SIGN-IN. A bare INSERT here handed the person at the
            // keyboard a raw "UNIQUE constraint failed: hms_sessions.token_hash".
            // Everywhere else in this node a repeated act is an update of what it
            // already created, and a session is no different.
            await using var fixture = await Fixture.CreateAsync();

            var cloud = new FakeCloud { Token = new string('d', 64) };
            var service = Access(fixture, cloud);

            var first = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            var sessionId = await fixture.Database.ScalarAsync<string>("SELECT id FROM hms_sessions");

            await service.LogoutAsync(first.Token);
            Assert.Null(await service.ResolveAsync(first.Token));

            fixture.Clock.Advance(System.TimeSpan.FromMinutes(5));

            var again = await service.LoginAsync(
                new LoginRequest { Username = "grace", Password = "correct-horse" });

            Assert.Equal(1, await fixture.CountAsync("hms_sessions"));

            // THE SAME ROW, revived rather than replaced — so one continuous
            // session does not show up in a session list as two.
            Assert.Equal(
                sessionId,
                await fixture.Database.ScalarAsync<string>("SELECT id FROM hms_sessions"));

            Assert.NotNull(await service.ResolveAsync(again.Token));
        });

        tests.Add("access", "a token of the wrong shape costs no query", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var service = Access(fixture, new FakeCloud());

            Assert.Null(await service.ResolveAsync(""));
            Assert.Null(await service.ResolveAsync("short"));
            Assert.Null(await service.ResolveAsync(new string('Z', 64)));
            Assert.Null(await service.ResolveAsync(new string('a', 63)));
        });
    }

    /// <summary>
    /// A local user row WITH a real-looking hash.
    /// </summary>
    /// <remarks>
    /// Planted on purpose in the tests that must prove no local check happens. If
    /// a fallback is ever added, these rows are what it would succeed against.
    /// </remarks>
    private static Task PlantUserAsync(Fixture fixture, string id, string username) =>
        fixture.SeedAsync(
            "hms_users", id, 1, "2026-01-01 00:00:00",
            ("username", username),
            ("password_hash", PlantedHash),
            ("full_name", "Grace Nankya"),
            ("is_active", 1));

    /// <summary>
    /// The session's idle window as one string: when it was last seen, and when
    /// it ends.
    /// </summary>
    /// <remarks>
    /// Both columns, because touching writes both and a test that watched only
    /// one would pass against a half-applied slide.
    /// </remarks>
    private static async Task<string> WindowAsync(Fixture fixture) =>
        await fixture.Database.ScalarAsync<string>(
            "SELECT COALESCE(last_seen_at, '') || '|' || COALESCE(expires_at, '') FROM hms_sessions")
        ?? "";

    private static AccessService Access(
        Fixture fixture,
        FakeCloud cloud,
        string peerUrl = "https://cloud.example.com",
        int idleMinutes = 15) =>
        new(
            new SessionRepository(fixture.Database),
            new NodeState(fixture.Database, fixture.Clock),
            Sync(fixture, cloud, peerUrl),
            fixture.Clock,
            fixture.Permits,
            new AccessSettings
            {
                BranchId = fixture.BranchId,
                BranchCode = "RS",
                PeerUrl = peerUrl,
                IdleTimeoutMinutes = idleMinutes,
                FirstSyncRounds = 50,
            },
            logger: null,
            cloudFactory: () => new CloudIdentity(
                peerUrl.Length == 0 ? "https://cloud.example.com" : peerUrl,
                handler: cloud.Keeping()));

    /// <summary>
    /// The REAL sync service over the fake cloud.
    /// </summary>
    /// <remarks>
    /// Not a stub. Sign-in's job is to get the tenant's data down, and a stubbed
    /// sync would assert that sign-in called something rather than that the
    /// medicines arrived.
    /// </remarks>
    private static SyncService Sync(Fixture fixture, FakeCloud cloud, string peerUrl) =>
        new(
            new SyncRepository(fixture.Database),
            fixture.Database,
            fixture.Clock,
            new SyncSettings
            {
                BranchId = fixture.BranchId,
                BranchCode = "RS",
                PeerUrl = peerUrl,
                Key = peerUrl.Length == 0 ? "" : "test-key",
                BatchSize = 500,
            },
            logger: null,
            peerFactory: () => new CloudPeer(
                peerUrl.Length == 0 ? "https://cloud.example.com" : peerUrl,
                "test-key",
                handler: cloud.Keeping()));
}
