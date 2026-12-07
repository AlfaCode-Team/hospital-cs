using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Printing;

namespace Hospital.Tests;

/// <summary>
/// A printer that is always exactly as broken as the test needs.
/// </summary>
/// <remarks>
/// <para>
/// THE ONE THING THAT CANNOT BE TESTED WITH REAL HARDWARE is the case the whole
/// delivery design exists for: the printer being off. A test suite that only
/// ever prints successfully would pass with the copy-number release removed, and
/// that is the defect which hands a patient a receipt stamped DUPLICATE for a
/// payment they made once.
/// </para>
/// <para>
/// IT RECORDS THE BYTES, NOT JUST THE CALL. What reaches the printer is the
/// assertion that matters — that the DUPLICATE banner is in the stream, that a
/// roll got ESC/POS and big paper did not, that a 58mm layout is 32 columns
/// wide. A spy that only counted calls would pass all of those while printing
/// nonsense.
/// </para>
/// </remarks>
public sealed class FakePrinter : IPrinterPort
{
    private readonly List<(PrinterTarget Printer, PrintPayload Payload)> _jobs = [];

    /// <summary>Set this and every send fails with it, as an unplugged printer would.</summary>
    public string? Offline { get; set; }

    /// <summary>What this machine should claim it can see.</summary>
    public IReadOnlyList<string> Queues { get; set; } = [];

    public IReadOnlyList<(PrinterTarget Printer, PrintPayload Payload)> Jobs => _jobs;

    public int Sent => _jobs.Count;

    public (PrinterTarget Printer, PrintPayload Payload) Last => _jobs[^1];

    /// <summary>The last job's bytes as text, for asserting on what the paper says.</summary>
    public string LastText => System.Text.Encoding.ASCII.GetString(Last.Payload.Bytes);

    public Task<PrintDelivery> SendAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken = default)
    {
        // RECORDED EVEN WHEN IT FAILS. A real printer that refuses a job has
        // still been sent one, and "did the node even try" is the first thing
        // to establish when a document does not come out.
        _jobs.Add((printer, payload));

        return Task.FromResult(
            Offline is null ? PrintDelivery.Ok() : PrintDelivery.Failed(Offline));
    }

    public Task<IReadOnlyList<string>> DiscoverAsync(
        string transport,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Queues);
}
