using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hkm.Plugin.ServiceHost.Api.Contracts;
using Hospital.Screens.Application;

namespace Hospital.Node;

/// <summary>
/// Closes tills that are past their deadline, once a minute.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD RUNS THIS ON ITS SCHEDULER (<c>ShiftService::closeOverdue</c>),
/// and the cloud cannot see a branch's open till. So the branch does it: a
/// till left open overnight is closed at its deadline, uncounted, and the
/// administrators are told — instead of the next morning's takings landing on
/// last night's drawer.
/// </para>
/// <para>
/// IT RUNS WITH OR WITHOUT A CLOUD. Unlike the sync timer this needs nothing
/// but the local database, and a branch that is offline is exactly the branch
/// whose tills nobody upstairs is watching.
/// </para>
/// </remarks>
public sealed class TillTimer : IHostedComponent
{
    private readonly TillKeeper _till;
    private readonly TimeSpan _interval;
    private readonly ILoggerPort? _logger;
    private CancellationTokenSource? _stopping;
    private Task? _loop;

    public TillTimer(TillKeeper till, TimeSpan interval, ILoggerPort? logger = null)
    {
        _till = till ?? throw new ArgumentNullException(nameof(till));
        _interval = interval;
        _logger = logger;
    }

    public string Name => "till-timer";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            return Task.CompletedTask;
        }

        _stopping = new CancellationTokenSource();
        _loop = RunAsync(_stopping.Token);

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
            await _loop.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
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
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _till.CloseOverdueAsync(cancellationToken).ConfigureAwait(false);

                if (result.Closed > 0 || result.Failed > 0)
                {
                    _logger?.Log(
                        result.Failed > 0 ? LogLevel.Warning : LogLevel.Notice,
                        "till.closed_overdue",
                        new Dictionary<string, object?>(2)
                        {
                            ["closed"] = result.Closed,
                            ["failed"] = result.Failed,
                        });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _logger?.Log(
                    LogLevel.Error,
                    "till.timer_faulted",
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
