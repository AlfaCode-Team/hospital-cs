using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hkm.Plugin.ServiceHost.Api.Contracts;
using Hospital.Sync.Api.Contracts;

namespace Hospital.Node;

/// <summary>
/// SYNC-2's timer: exchange with the cloud every so often, for ever.
/// </summary>
/// <remarks>
/// <para>
/// A HOSTED COMPONENT RATHER THAN A <see cref="System.Threading.Timer"/>, so it
/// starts and stops with the rest of the node and the service manager's stop
/// deadline covers it. A bare timer would still be firing while the process was
/// being torn down, which is how a half-sent batch happens.
/// </para>
/// <para>
/// IT NEVER THROWS OUT OF THE LOOP, and this is the property that matters most.
/// There is nobody on the stack above a timer tick: an exception that escapes
/// kills the loop, and the node then runs for weeks looking perfectly healthy
/// while never synchronising again. Every failure is already recorded by the
/// service; this catches whatever the service could not and keeps the loop
/// alive.
/// </para>
/// <para>
/// THE FIRST EXCHANGE IS DELAYED, not immediate. A node restarting is often a
/// node whose network has just come back, and hammering the cloud at the moment
/// every node in the region restarts is how a flap becomes an outage.
/// </para>
/// <para>
/// IT DISPATCHES THE <c>sync.now</c> ACTION RATHER THAN HOLDING AN
/// <see cref="ISyncService"/>, because the service is bound into a REQUEST-SCOPED
/// <c>ModuleContainer</c> and a timer that captured one instance would hold a
/// scope open for the life of the process. Going through the pipeline also means
/// a tick gets the same filters, error pipeline and correlation id a call from a
/// screen does — one path, exercised by both.
/// </para>
/// </remarks>
public sealed class SyncTimer : IHostedComponent
{
    private readonly ActionPipeline _actions;
    private readonly TimeSpan _interval;
    private readonly ILoggerPort? _logger;

    private CancellationTokenSource? _stopping;
    private Task? _loop;

    public SyncTimer(ActionPipeline actions, TimeSpan interval, ILoggerPort? logger = null)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _interval = interval;
        _logger = logger;
    }

    public string Name => "sync-timer";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            _logger?.Log(LogLevel.Notice, "sync.timer_disabled");

            return Task.CompletedTask;
        }

        _stopping = new CancellationTokenSource();
        _loop = RunAsync(_stopping.Token);

        _logger?.Log(
            LogLevel.Notice,
            "sync.timer_started",
            new Dictionary<string, object?>(1) { ["everySeconds"] = (int)_interval.TotalSeconds });

        // DELIBERATELY NOT AWAITED. StartAsync returning is what tells the host
        // the component is up; awaiting the loop here would mean the node never
        // finished starting.
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stopping is null || _loop is null)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);

        try
        {
            // Bounded by the caller's token, which carries the service manager's
            // stop deadline. An exchange in flight is abandoned rather than
            // waited out: the cursor has not moved, so it simply happens again.
            await _loop.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: either our own cancellation or the host's deadline.
        }
        finally
        {
            _stopping.Dispose();
            _stopping = null;
            _loop = null;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // A short, jittered first delay. Fixed, every node that restarts
        // together would dial out together.
        var startup = TimeSpan.FromSeconds(5 + Random.Shared.Next(0, 25));

        try
        {
            await Task.Delay(startup, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _actions
                    .DispatchAsync("sync.tick", payload: null, identity: null, cancellationToken)
                    .ConfigureAwait(false);

                // `sync.now` reports a failed EXCHANGE as a successful action
                // carrying the errors (see SyncController.Now), so a null here
                // means the action itself failed — a boot or wiring fault, not a
                // network one.
                var outcome = result.Value<SyncOutcome>();

                if (outcome is null)
                {
                    _logger?.Log(
                        LogLevel.Error,
                        "sync.timer_action_failed",
                        new Dictionary<string, object?>(2)
                        {
                            ["status"] = result.Status.ToString(),
                            ["error"] = result.Error?.Message,
                        });
                }
                else if (outcome.Pushed > 0 || outcome.Pulled > 0 || !outcome.Succeeded)
                {
                    _logger?.Log(
                        outcome.Succeeded ? LogLevel.Info : LogLevel.Warning,
                        "sync.timer_tick",
                        new Dictionary<string, object?>(3)
                        {
                            ["pushed"] = outcome.Pushed,
                            ["pulled"] = outcome.Pulled,
                            ["errors"] = outcome.Errors.Count == 0
                                ? null
                                : string.Join(" | ", outcome.Errors),
                        });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // The loop survives anything. See the class note.
                _logger?.Log(
                    LogLevel.Error,
                    "sync.timer_faulted",
                    new Dictionary<string, object?>(1) { ["error"] = e.Message });
            }

            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
