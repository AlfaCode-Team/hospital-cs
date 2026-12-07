using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Access;
using Hospital.Clinical;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Sync;

namespace Hospital.Tests.Unit;

/// <summary>
/// Every declared action can be BUILT by the real container.
/// </summary>
/// <remarks>
/// <para>
/// THE GAP THESE FILL, AND IT COST A WORKING BUILD. Every other test in this
/// suite constructs a service by hand — <c>new VisitService(repository, …)</c> —
/// which is what makes them fast and what makes them blind: the container never
/// runs, so nothing checks that the container CAN build what the manifest says
/// it will.
/// </para>
/// <para>
/// It could not. All three modules enforce the permission matrix, and each bound
/// its own <c>Permits</c> with <c>BindInternal</c>. The kernel's ModuleContainer
/// keeps ONE owner per type, so the last module to register owned it and the
/// other two threw <c>ScopeViolationException</c> on the first request that
/// reached them. 111 tests passed. The node refused <c>sync.status</c> — which
/// is the console's own heartbeat, so the symptom was a node that started
/// perfectly and whose every screen said it was broken.
/// </para>
/// <para>
/// SO THE TEST IS DELIBERATELY NOT ABOUT ANY ACTION'S BEHAVIOUR. It dispatches
/// each one with an empty payload and no identity, and asserts only that the
/// failure is not the container's. A validation error, a 401, a not-found are
/// all passes: they mean the handler was reached, which is the entire question.
/// </para>
/// </remarks>
public static class WiringTests
{
    /// <summary>
    /// Failures that mean the wiring is wrong, as opposed to the input being empty.
    /// </summary>
    /// <remarks>
    /// MATCHED ON A PREFIX, because the container reports several of these
    /// (<c>container.scope_violation</c>, <c>container.unresolvable</c>,
    /// <c>container.circular</c>) and every one of them is this bug.
    /// </remarks>
    private static readonly string[] Wiring = ["container.", "kernel."];

    public static void Register(TestRegistry tests)
    {
        tests.Add("wiring", "every declared action can be built by the real container", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var kernel = Build(fixture);
            var names = kernel.Manifests.Actions.Keys.OrderBy(static name => name, StringComparer.Ordinal).ToList();

            Assert.True(
                names.Count >= 12,
                $"Only {names.Count} action(s) compiled. The manifests did not load, so this "
                + "test is passing by having nothing to check.");

            var broken = new List<string>();

            foreach (var name in names)
            {
                var result = await kernel.Actions.DispatchAsync(name, new { });
                var code = result.Error?.Code ?? "";

                if (Wiring.Any(prefix => code.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    broken.Add($"{name}: {code} — {result.Error?.Message}");
                }
            }

            Assert.True(
                broken.Count == 0,
                "The container cannot build what these actions need:\n  " + string.Join("\n  ", broken));
        });

        /*
         * AND A PARTIAL LOAD IS REFUSED, WHICH IS WHY THE TEST ABOVE IS ENOUGH.
         *
         * The first version of this was "each module's actions build with only
         * that module loaded" — the obvious way to catch a module leaning on a
         * binding another module happens to make. It cannot be written here,
         * and the reason is the guarantee itself: these three modules' requires[]
         * form one closure, and the kernel REFUSES to boot a module whose
         * required domain nobody solves. There is no partial load to test.
         *
         * So this pins that refusal instead. It is the same anti-typo guard the
         * PHP kernel has, and it is what makes the whole-kernel test above
         * sufficient: a module cannot quietly acquire a dependency on another
         * without declaring it, because an undeclared domain is a
         * ScopeViolationException and a declared one that is absent is a dead
         * boot with a message naming it.
         */
        tests.Add("wiring", "a module whose required domain is absent fails the boot", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var failed = false;

            try
            {
                // The access module requires the sync domain: sign-in is verified
                // at the cloud, every time, so it cannot be built without it.
                Build(fixture, typeof(AccessModule));
            }
            catch (Exception error)
            {
                failed = true;

                Assert.True(
                    error.Message.Contains("sync", StringComparison.OrdinalIgnoreCase),
                    "The boot failed, but the message does not name the missing domain. "
                    + "The message is the whole value of failing at boot: "
                    + error.Message);
            }

            Assert.True(
                failed,
                "A kernel built with the access module alone booted successfully. Its "
                + "module.json requires the sync domain, so either the requirement was "
                + "dropped or the boot stopped checking — and in both cases the first "
                + "sign-in is where it is discovered.");
        });
    }

    /// <summary>
    /// A real kernel over the fixture's database.
    /// </summary>
    /// <remarks>
    /// THE SAME PORTS AND THE SAME BINDINGS AS <c>Program.cs</c>, because a test
    /// that wires them differently is testing its own wiring. If one of these
    /// moves in the bootstrap, it must move here — and the test above is what
    /// notices that it did not.
    /// </remarks>
    private static Kernel Build(Fixture fixture, params Type[] modules)
    {
        var chosen = modules.Length > 0
            ? modules
            : [typeof(ClinicalModule), typeof(SyncModule), typeof(AccessModule)];

        return Kernel.Configure()
            .WithApplicationName("WiringTests")
            .WithPorts(ports => ports
                .Bind<IDatabasePort>(_ => fixture.Database)
                .Bind<IClockPort>(_ => fixture.Clock)

                // BOUND, NOT OMITTED. Program.cs binds a real logger, and a
                // service that takes ILoggerPort non-optionally cannot be built
                // without one — so leaving it out here would fail every action
                // for a reason the node does not have.
                .Bind<ILoggerPort>(_ => NullLogger.Instance)
                // BOUND BECAUSE Program.cs BINDS IT. This test is a copy of the
                // node's composition, so every port the real one binds has to
                // be here — and when printing was added, this test is what
                // reported the omission, by name, on nine actions at once.
                .Bind<IPrinterPort>(_ => new FakePrinter())
                .Bind<IPermits>(resolver => new Permits(
                    new GrantStore(resolver.Make<IDatabasePort>(), resolver.Make<IClockPort>()))))
            .WithModules(chosen)
            .WithEssentialModules(chosen)
            .Build();
    }
}
