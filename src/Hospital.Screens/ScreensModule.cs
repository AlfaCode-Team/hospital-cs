using System;
using System.Collections.Generic;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Container;
using AlfacodeTeam.ServicePlatform.Contracts;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;

namespace Hospital.Screens;

/// <summary>
/// The branch console's screens — all of the cloud's, gated by role.
/// </summary>
/// <remarks>
/// <para>
/// ITS OWN MODULE, NOT PART OF CLINICAL. It reads and writes nearly every table
/// in the schema, which is precisely why it must not sit inside the module that
/// owns visits: a domain that owns everything owns nothing, and the scope rules
/// stop meaning anything. This module owns the CONSOLE — which screens exist and
/// who may open them — and reaches the tables generically, under the same
/// permission gate the cloud uses.
/// </para>
/// </remarks>
public sealed class ScreensModule : ModuleBase
{
    public override string Solves => "hospital.screens";

    public override IReadOnlyList<string> Requires => Array.Empty<string>();

    public override IReadOnlyList<Type> Exposes => [typeof(IScreenService)];

    public override void Register(ModuleContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);

        // THE PLANNER IS RESOLVED AGAINST THE LIVE SCHEMA, ONCE.
        //
        // Reading `pragma table_info` for a hundred and thirteen tables is not
        // something to do per request, and the answer cannot change while the
        // process runs — the schema is applied at startup, before this. So it is
        // built on first use and held for the life of the container, and every
        // action it could not resolve is a sentence the console can show.
        container.BindInternal<SchemaFacts>(
            r => SchemaCatalogue.ReadAsync(r.Make<IDatabasePort>()).GetAwaiter().GetResult());

        container.BindInternal<ActionPlanner>(
            r => new ActionPlanner(DeclarationLoader.Current, r.Make<SchemaFacts>()));

        // ── THE BOOKKEEPING IS BUILT HERE, NOT RESOLVED ────────────────────
        //
        // UnitOfWork, AuditTrail and NumberSequence are NOT bound by this
        // module, and that is deliberate. The kernel keeps ONE owner per type:
        // Clinical binds all three with BindInternal, so a second BindInternal
        // of the same type is refused — "Cannot resolve internal UnitOfWork from
        // scope [hospital.screens]. It is internal to [hospital.operations]" —
        // and the node will not start. Every unit test stayed green through it,
        // because a test builds the service by hand and never runs the boot.
        //
        // Binding them as ports is refused too: PortBinder takes interfaces
        // only, on the ground that a port is a contract.
        //
        // So they are constructed, not resolved. All three are stateless over
        // the one app-lifetime IDatabasePort — the single gated connection — so
        // a second instance writes through exactly the same connection, with
        // the same branch, the same clock and the same counters in the same
        // table. There is nothing for two copies to disagree about.
        container.BindInternal<ScreenWriter>(r =>
        {
            var branchId = r.Make<ConfigRepository>().Get("HMS_BRANCH_ID");
            var db = r.Make<IDatabasePort>();
            var work = new UnitOfWork(db, r.Make<IClockPort>(), branchId);

            return new ScreenWriter(
                db,
                work,
                new AuditTrail(db, work, r.Make<ILoggerPort>()),
                r.Make<ActionPlanner>(),
                new NumberSequence(db, r.Make<IClockPort>()),
                branchId,
                r.Make<ConfigRepository>().Get("HMS_BRANCH_CODE", "LOCAL"));
        });

        container.Bind<IScreenService>(r => new ScreenService(
            r.Make<IDatabasePort>(),
            r.Make<IPermits>(),
            r.Make<ActionPlanner>(),
            r.Make<ScreenWriter>(),
            r.Make<SchemaFacts>(),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_ID")));
    }
}
