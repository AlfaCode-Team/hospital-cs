using System;
using System.Collections.Generic;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Container;
using AlfacodeTeam.ServicePlatform.Contracts;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Clinical;

/// <summary>
/// The clinical domain — <c>hospital.operations</c>.
/// </summary>
/// <remarks>
/// REPOSITORIES AND THE UNIT OF WORK ARE INTERNAL. Another module resolving a
/// repository would be writing rows without a stamp, which is how a row reaches
/// the cloud with no revision and therefore never reaches it at all. The two
/// service contracts are the whole published surface.
/// </remarks>
public sealed class ClinicalModule : ModuleBase
{
    public override string Solves => "hospital.operations";

    public override IReadOnlyList<string> Requires => Array.Empty<string>();

    public override IReadOnlyList<Type> Exposes =>
    [
        typeof(IPatientService),
        typeof(IVisitService),
        typeof(ITriageService),
        typeof(IPrintService),
        typeof(IPrinterService),
    ];

    public override void Register(ModuleContainer container)
    {
        container.BindInternal<PatientRepository>(r => new PatientRepository(r.Make<IDatabasePort>()));
        container.BindInternal<VisitRepository>(r => new VisitRepository(r.Make<IDatabasePort>()));
        container.BindInternal<VitalsRepository>(r => new VitalsRepository(r.Make<IDatabasePort>()));
        container.BindInternal<PrintLogRepository>(r => new PrintLogRepository(r.Make<IDatabasePort>()));
        container.BindInternal<DocumentRepository>(r => new DocumentRepository(r.Make<IDatabasePort>()));

        // READING hms_settings, WHICH NOTHING IN THIS NODE DID UNTIL PRINTING
        // NEEDED IT. The rows were arriving down the sync and being stored and
        // never opened — invisible, because no screen that existed needed the
        // hospital's own name. A receipt does.
        container.BindInternal<SettingsRepository>(r => new SettingsRepository(r.Make<IDatabasePort>()));

        // THE PRINTER REGISTRY AND THE SPOOL ARE INTERNAL, THE PORT IS NOT.
        // These two read and write `node_` tables that belong to this computer,
        // so they are this module's business; IPrinterPort is infrastructure
        // bound once for the process in Program.cs, like IDatabasePort.
        container.BindInternal<PrinterRegistry>(
            r => new PrinterRegistry(r.Make<IDatabasePort>(), r.Make<IClockPort>()));

        container.BindInternal<PrintQueue>(
            r => new PrintQueue(r.Make<IDatabasePort>(), r.Make<IClockPort>()));

        container.BindInternal<NumberSequence>(
            r => new NumberSequence(r.Make<IDatabasePort>(), r.Make<IClockPort>()));

        container.BindInternal<UnitOfWork>(
            r => new UnitOfWork(
                r.Make<IDatabasePort>(),
                r.Make<IClockPort>(),
                r.Make<ConfigRepository>().Get("HMS_BRANCH_ID")));

        // THE AUDIT TRAIL IS INTERNAL TOO. It writes to a table that
        // synchronises, with its own transaction and its own revision; a module
        // reaching in to log on this one's behalf would be writing hospital
        // history under the wrong domain's name.
        container.BindInternal<AuditTrail>(
            r => new AuditTrail(
                r.Make<IDatabasePort>(),
                r.Make<UnitOfWork>(),
                r.Make<ILoggerPort>()));

        container.Bind<IPatientService>(r => new PatientService(
            r.Make<PatientRepository>(),
            r.Make<NumberSequence>(),
            r.Make<UnitOfWork>(),
            r.Make<AuditTrail>(),
            r.Make<IPermits>(),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_CODE", "LOCAL")));

        container.Bind<ITriageService>(r => new TriageService(
            r.Make<VitalsRepository>(),
            r.Make<VisitRepository>(),
            r.Make<UnitOfWork>(),
            r.Make<AuditTrail>(),
            r.Make<IPermits>()));

        container.Bind<IVisitService>(r => new VisitService(
            r.Make<VisitRepository>(),
            r.Make<PatientRepository>(),
            r.Make<VitalsRepository>(),
            r.Make<NumberSequence>(),
            r.Make<UnitOfWork>(),
            r.Make<AuditTrail>(),
            r.Make<IPermits>(),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_CODE", "LOCAL")));

        container.Bind<IPrintService>(r => new PrintService(
            r.Make<PatientRepository>(),
            r.Make<VisitRepository>(),
            r.Make<PrintLogRepository>(),
            r.Make<DocumentRepository>(),
            r.Make<SettingsRepository>(),
            r.Make<PrinterRegistry>(),
            r.Make<PrintQueue>(),
            r.Make<IPrinterPort>(),
            r.Make<UnitOfWork>(),
            r.Make<AuditTrail>(),
            r.Make<IPermits>(),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_CODE", "LOCAL"),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_ID")));

        container.Bind<IPrinterService>(r => new PrinterService(
            r.Make<PrinterRegistry>(),
            r.Make<SettingsRepository>(),
            r.Make<IPrinterPort>(),
            r.Make<UnitOfWork>(),
            r.Make<AuditTrail>(),
            r.Make<IPermits>(),
            r.Make<ConfigRepository>().Get("HMS_BRANCH_ID")));
    }

    /// <summary>
    /// Register the stage that makes a silent write impossible.
    /// </summary>
    /// <remarks>
    /// <para>
    /// REGISTERED HERE BECAUSE THIS MODULE OWNS THE BOOKKEEPING. <see cref="UnitOfWork"/>
    /// and <see cref="AuditTrail"/> are bound by this module and borrowed by the
    /// others, so the module that owns writing is the one that should own the
    /// guarantee about writing. The hook itself is pipeline-wide: <c>Boot</c> runs
    /// once for every registered module at materialize, so the stage covers actions
    /// handled by Access, Screens and Sync too, not only this module's.
    /// </para>
    /// <para>
    /// PRIORITY 90 PUTS IT WITH OBSERVABILITY, outside anything a feature adds to the
    /// same slot later. The ledger must wrap the handler to see what the handler
    /// wrote, so this stage wants to be the outermost one in its slot rather than
    /// sharing the middle of it.
    /// </para>
    /// </remarks>
    public override void Boot(IKernelBootContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Actions.Hook(ActionHookSlot.AfterExecute, typeof(AuditFallbackStage), priority: 90);
    }
}
