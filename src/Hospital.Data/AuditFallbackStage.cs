using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// The line that gets written when nothing else wrote one.
/// </summary>
/// <remarks>
/// <para>
/// WHAT IT GUARANTEES: no act that changes this branch's data goes unattributed.
/// Services audit by name and those lines are better — <c>patient.registered</c>
/// says what happened, where a fallback only says that something did. This stage
/// never competes with them; it fires only when <see cref="WriteLedger.IsSilent"/>
/// reports a committed change with no line to explain it.
/// </para>
/// <para>
/// THE ACTION NAME IS THE FALLBACK'S WHOLE VALUE, and it is why this is a pipeline
/// stage rather than something inside <see cref="UnitOfWork"/>. Down there the only
/// honest description is "a transaction committed". Up here the act is called
/// <c>patient.register</c> or <c>screens.write</c>, which is what the person did,
/// so the line reads as an action rather than as a database event. It is suffixed
/// <c>.unnamed</c> so nobody mistakes one for a line a service meant to write, and
/// so they can be listed and fixed.
/// </para>
/// <para>
/// IT RUNS AT <see cref="ActionHookSlot.AfterExecute"/>, which in an onion means it
/// wraps the handler: the ledger is opened on the way in and read on the way out.
/// The slot also guarantees the identity is resolved and the per-action container
/// exists, which are the two things the line needs.
/// </para>
/// <para>
/// A FAILED ACTION IS STILL AUDITED IF IT WROTE. The result is not consulted,
/// deliberately: a handler that committed a change and then threw has changed the
/// data, and that is exactly the case an audit log is kept for. Equally, an action
/// that threw before writing anything leaves <see cref="WriteLedger.Wrote"/> false
/// and nothing is recorded.
/// </para>
/// <para>
/// IT NEVER THROWS, for <see cref="AuditTrail"/>'s reason: a till that will not
/// open because logging is unhappy is worse than a missing line. A stage that threw
/// here would also turn a successful act into a 500 AFTER its data was committed.
/// </para>
/// </remarks>
public sealed class AuditFallbackStage : IActionStage
{
    /// <summary>What a fallback action name ends with.</summary>
    /// <remarks>
    /// Public because it is a contract with whoever reads the log: this is the
    /// string that distinguishes "nobody named this" from a real action, and a
    /// test asserts on it rather than on a literal spelled twice.
    /// </remarks>
    public const string UnnamedSuffix = ".unnamed";

    public async ValueTask<ActionResult> HandleAsync(ActionRequest request, ActionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        using var scope = WriteLedger.Begin();

        var result = await next(request).ConfigureAwait(false);

        if (scope.Ledger.IsSilent)
        {
            await RecordAsync(request).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Write the fallback line, or give up quietly.
    /// </summary>
    /// <remarks>
    /// EVERYTHING IS RESOLVED HERE, NOT IN A CONSTRUCTOR, because a stage is built
    /// once for the life of the process and shared by every action: a database port
    /// captured in a field would be the right one, but a branch id captured at boot
    /// would be read before <c>configure</c> had ever run on a fresh node.
    /// <see cref="UnitOfWork"/> and <see cref="AuditTrail"/> are CONSTRUCTED rather
    /// than resolved for the reason given in <c>ScreensModule.Register</c> — the
    /// kernel keeps one owner per type and Clinical already owns both.
    /// </remarks>
    private static async Task RecordAsync(ActionRequest request)
    {
        ILoggerPort? logger = null;

        try
        {
            if (request.Container is not { } container)
            {
                return;
            }

            var db = container.Make<IDatabasePort>();
            var clock = container.Make<IClockPort>();
            logger = container.Make<ILoggerPort>();

            var branchId = container.Make<ConfigRepository>().Get("HMS_BRANCH_ID");

            var audit = new AuditTrail(db, new UnitOfWork(db, clock, branchId), logger);

            var identity = request.Identity;

            await audit.RecordAsync(
                request.Name + UnnamedSuffix,
                entity: null,
                entityId: null,
                userId: identity.IsAuthenticated ? identity.UserId : null,
                username: identity.IsAuthenticated ? identity.Username : null,
                details: new Dictionary<string, object?>(2, StringComparer.Ordinal)
                {
                    // THE CORRELATION ID IS THE POINT OF THE DETAILS. A fallback
                    // line cannot say what changed, so the next best thing is a
                    // handle on the request that changed it: the same id is on the
                    // log lines and on the response the client saw.
                    ["correlationId"] = request.CorrelationId,
                    ["note"] = "No service recorded an audit line for this act.",
                },
                ip: null).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.Log(
                LogLevel.Warning,
                "hospital.audit_fallback_lost",
                new Dictionary<string, object?>(2)
                {
                    ["action"] = request.Name,
                    ["error"] = e.Message,
                });
        }
    }
}
