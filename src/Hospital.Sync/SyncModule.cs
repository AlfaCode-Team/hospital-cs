using System;
using System.Collections.Generic;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Container;
using AlfacodeTeam.ServicePlatform.Contracts;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data.Policy;
using Hospital.Sync.Api.Contracts;
using Hospital.Sync.Application;
using Hospital.Sync.Infrastructure;

namespace Hospital.Sync;

/// <summary>
/// The sync domain — <c>sync.offline</c>.
/// </summary>
/// <remarks>
/// <para>
/// REQUIRES NOTHING. Synchronisation reads and writes 76 tables that other
/// domains own, and it does so WITHOUT depending on any of them, because it
/// never interprets a row — it moves whole rows by revision. Declaring
/// <c>hospital.operations</c> here would pull the clinical module into the
/// dependency graph of a timer tick, for no access it actually needs.
/// </para>
/// <para>
/// THE SERVICE IS A SINGLETON WITHIN ITS CONTAINER, because it holds the
/// one-exchange-at-a-time gate. Bound per resolution, two callers would each get
/// their own gate and the gate would guard nothing.
/// </para>
/// </remarks>
public sealed class SyncModule : ModuleBase
{
    public override string Solves => "sync.offline";

    public override IReadOnlyList<string> Requires => Array.Empty<string>();

    public override IReadOnlyList<Type> Exposes => [typeof(ISyncService)];

    public override void Register(ModuleContainer container)
    {
        container.BindInternal<SyncRepository>(resolver => new SyncRepository(resolver.Make<IDatabasePort>()));

        container.Bind<ISyncService>(
            resolver => new SyncService(
                resolver.Make<SyncRepository>(),
                resolver.Make<IDatabasePort>(),
                resolver.Make<IClockPort>(),
                Settings(resolver.Make<ConfigRepository>()),
                Optional<ILoggerPort>(resolver)),
            shared: true);
    }

    /// <summary>
    /// Read the node's sync settings out of configuration.
    /// </summary>
    /// <remarks>
    /// EVERY KEY HERE IS DECLARED IN module.json, so a missing required one fails
    /// the boot with a message naming it rather than producing a node that starts
    /// cleanly and silently never synchronises. That is the whole reason the
    /// manifest lists them.
    /// </remarks>
    public static SyncSettings Settings(ConfigRepository config) => new()
    {
        BranchId = config.Get("HMS_BRANCH_ID"),
        BranchCode = config.Get("HMS_BRANCH_CODE", "LOCAL"),
        PeerUrl = config.Get("HMS_SYNC_PEER_URL").TrimEnd('/'),
        Key = config.Get("HMS_SYNC_KEY"),
        BatchSize = Math.Clamp(config.Int("HMS_SYNC_BATCH", 500), 1, 5000),
        AllowInsecure = config.Bool("HMS_SYNC_ALLOW_INSECURE"),
    };

    /// <summary>
    /// A port the node may not have bound.
    /// </summary>
    /// <remarks>
    /// The logger is genuinely optional: a node started from a terminal for a
    /// one-off command has nowhere to log to, and refusing to run without a sink
    /// would be the wrong trade. Resolved defensively rather than declared in
    /// <c>ports</c>, which would make it required at boot.
    /// </remarks>
    private static T? Optional<T>(IResolver resolver)
        where T : class
    {
        try
        {
            return resolver.Make<T>();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
