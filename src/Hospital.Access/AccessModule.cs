using System;
using System.Collections.Generic;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Container;
using AlfacodeTeam.ServicePlatform.Contracts;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Access.Api.Contracts;
using Hospital.Access.Application;
using Hospital.Access.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Sync.Api.Contracts;

namespace Hospital.Access;

/// <summary>
/// The sign-in domain — <c>hospital.access</c>.
/// </summary>
/// <remarks>
/// <para>
/// REQUIRES <c>sync.offline</c>, AND ONLY FOR ITS PUBLISHED CONTRACT. Sign-in is
/// the moment this node's data arrives, so it calls <see cref="ISyncService"/> —
/// the interface the sync module exposes, never its repository or its cloud peer.
/// That is the one sanctioned way across a module boundary, and declaring the
/// domain here is what puts sync into a sign-in's dependency graph.
/// </para>
/// <para>
/// WHY NOT PUT SIGN-IN INSIDE THE SYNC MODULE and avoid the edge: because they
/// are different domains that fail differently. Sync is a background timer that
/// may be down for a week without anybody minding; sign-in is a person waiting at
/// a keyboard who must be told which of two completely different things went
/// wrong. Folding them together would make one module that owns both the
/// hospital's credentials and its replication, and the first thing it would lose
/// is that distinction.
/// </para>
/// <para>
/// THE SERVICE IS NOT SHARED WITHIN ITS CONTAINER, unlike the sync service: it
/// holds no gate and no state, and each action gets a fresh one. Two people
/// signing in at once is an ordinary thing that must not queue.
/// </para>
/// </remarks>
public sealed class AccessModule : ModuleBase
{
    public override string Solves => "hospital.access";

    public override IReadOnlyList<string> Requires => ["sync.offline"];

    public override IReadOnlyList<Type> Exposes => [typeof(IAccessService)];

    public override void Register(ModuleContainer container)
    {
        container.BindInternal<SessionRepository>(
            resolver => new SessionRepository(resolver.Make<IDatabasePort>()));

        // This computer's own notes — the clock measurement sign-in takes. A
        // local table, never synchronised; see NodeState.
        container.BindInternal<NodeState>(
            resolver => new NodeState(resolver.Make<IDatabasePort>(), resolver.Make<IClockPort>()));

        container.Bind<IAccessService>(resolver => new AccessService(
            resolver.Make<SessionRepository>(),
            resolver.Make<NodeState>(),
            resolver.Make<ISyncService>(),
            resolver.Make<IClockPort>(),
            resolver.Make<IPermits>(),
            Settings(resolver.Make<ConfigRepository>()),
            Optional<ILoggerPort>(resolver),
            cloudFactory: null,

            // CONSTRUCTED, NOT RESOLVED, for the reason ScreensModule.Register
            // spells out: the kernel keeps one owner per type and Clinical already
            // binds UnitOfWork and AuditTrail with BindInternal, so a second
            // BindInternal here is refused and the node will not start. Both are
            // stateless over the one app-lifetime IDatabasePort, so a second
            // instance writes through the same connection with the same counters.
            audit: Audit(resolver)));
    }

    /// <summary>
    /// This module's own audit trail, over the node's one database connection.
    /// </summary>
    private static AuditTrail Audit(IResolver resolver)
    {
        var db = resolver.Make<IDatabasePort>();

        return new AuditTrail(
            db,
            new UnitOfWork(db, resolver.Make<IClockPort>(), resolver.Make<ConfigRepository>().Get("HMS_BRANCH_ID")),
            Optional<ILoggerPort>(resolver));
    }

    /// <summary>
    /// Read this module's settings out of configuration.
    /// </summary>
    /// <remarks>
    /// EVERY KEY IS DECLARED IN module.json, so a missing required one fails the
    /// boot with a message naming it rather than producing a node where nobody can
    /// sign in and nothing says why.
    /// </remarks>
    public static AccessSettings Settings(ConfigRepository config) => new()
    {
        BranchId = config.Get("HMS_BRANCH_ID"),
        BranchCode = config.Get("HMS_BRANCH_CODE", "LOCAL"),
        PeerUrl = config.Get("HMS_SYNC_PEER_URL").TrimEnd('/'),
        AllowInsecure = config.Bool("HMS_SYNC_ALLOW_INSECURE"),
        IdleTimeoutMinutes = Math.Clamp(config.Int("HMS_IDLE_TIMEOUT_MINUTES", 15), 1, 1440),
        FirstSyncRounds = Math.Clamp(config.Int("HMS_FIRST_SYNC_ROUNDS", 500), 1, 100_000),
    };

    /// <summary>A port the node may not have bound. See the sync module's note.</summary>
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
