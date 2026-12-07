using System;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.HttpRouting.Api.Contracts;
using Hkm.Plugin.Json;
using Hospital.Clinical.Domain;
using Hospital.Node;

namespace Hospital.Tests.Unit;

/// <summary>
/// The URLs the console actually asks for, matched against the real table.
/// </summary>
/// <remarks>
/// <para>
/// WHY THIS FILE EXISTS. Every queue but two answered <c>404</c> for a while,
/// and nothing in this suite noticed: the route was declared
/// <c>/api/hms/visits/queues/{queue:alpha}</c>, and <c>alpha</c> is letters
/// only, so <c>waiting_doctor</c> — eight of the ten statuses — could not match
/// it. The service tests call <c>IVisitService</c> directly and never form a
/// URL, so the gap between "the service works" and "the screen works" was
/// exactly the width of a parameter type.
/// </para>
/// <para>
/// IT IS DRIVEN BY <see cref="VisitStatus.All"/>, so a status added later is
/// covered without anybody remembering to add a case here.
/// </para>
/// </remarks>
public static class RoutingTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("routing", "every queue has a URL that matches", async () =>
        {
            var table = Table();

            foreach (var status in VisitStatus.All)
            {
                var path = "/api/hms/visits/queues/" + status;

                Assert.True(
                    table.Match("GET", path).Found,
                    $"[GET {path}] matches no route. The console's own tiles link to it, so "
                    + "the whole queue would read as empty — check the {queue:…} parameter type.");
            }

            // The department short names the cloud's API takes, too.
            foreach (var queue in new[] { "triage", "doctor", "lab", "payment", "pharmacy" })
            {
                Assert.True(
                    table.Match("GET", "/api/hms/visits/queues/" + queue).Found,
                    $"[GET /api/hms/visits/queues/{queue}] matches no route.");
            }

            await Task.CompletedTask;
        });

        tests.Add("routing", "the timer's own sync verb is unreachable from the network", async () =>
        {
            var table = Table();

            // sync.tick IS UNGATED, and the only thing that makes that safe is
            // that nothing routes it: HospitalApi declares literal routes and
            // no catch-all, so there is no URL that reaches it. The moment
            // somebody adds one, "anybody may force a sync" becomes true and
            // this test is what says so.
            foreach (var method in new[] { "GET", "POST", "PUT", "DELETE" })
            {
                foreach (var path in new[]
                {
                    "/api/hms/sync/tick",
                    "/api/hms/sync/sync.tick",
                    "/api/hms/sync.tick",
                })
                {
                    Assert.False(
                        table.Match(method, path).Found,
                        $"[{method} {path}] matches a route. sync.tick is not permission-checked "
                        + "because nothing can reach it — routing it makes forcing a sync public.");
                }
            }

            // And the gated one IS routed, or the console's button does nothing.
            Assert.True(table.Match("POST", "/api/hms/sync/now").Found, "forcing a sync");

            await Task.CompletedTask;
        });

        tests.Add("routing", "the counts and the move routes match", async () =>
        {
            var table = Table();

            Assert.True(table.Match("GET", "/api/hms/visits/queues").Found, "the counts URL");
            Assert.True(table.Match("POST", "/api/hms/visits").Found, "opening a visit");

            // {id:uuid} — UnitOfWork.NewId() is Guid.NewGuid().ToString(), which
            // is the "D" form this type accepts. A node that minted ids in any
            // other shape would 404 on every move.
            var id = Hospital.Data.UnitOfWork.NewId();

            Assert.True(
                table.Match("POST", $"/api/hms/visits/{id}/status").Found,
                $"[POST /api/hms/visits/{id}/status] matches no route, so no visit could ever be moved. "
                + "UnitOfWork.NewId() and the {id:uuid} parameter disagree.");

            // Triage hangs off a visit, so it shares the same {id:uuid}.
            Assert.True(
                table.Match("POST", $"/api/hms/visits/{id}/vitals").Found,
                "recording vitals");

            Assert.True(
                table.Match("GET", $"/api/hms/visits/{id}/vitals").Found,
                "reading the vitals history");

            // And a non-uuid must NOT match: the guard is the point.
            Assert.False(
                table.Match("POST", "/api/hms/visits/not-a-uuid/status").Found,
                "{id:uuid} accepted something that is not a uuid.");

            await Task.CompletedTask;
        });
    }

    /// <summary>
    /// The node's real route table.
    /// </summary>
    /// <remarks>
    /// THE ONE THE NODE SERVES, built by <see cref="HospitalApi.Build"/> — not a
    /// re-declaration of the routes in the test, which would pass while the node
    /// 404s. The handlers need an action pipeline and a codec to be CONSTRUCTED,
    /// but nothing here invokes one: matching a path is pure.
    /// </remarks>
    private static IRouteTable Table()
    {
        var kernel = Kernel.Configure().WithApplicationName("RoutingTests").Build();

        return HospitalApi.Build(kernel.Actions, JsonFactory.From(kernel.Config));
    }
}
