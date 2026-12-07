using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Printing;

/// <summary>
/// The printer port — four transports behind one method.
/// </summary>
/// <remarks>
/// <para>
/// THIS IS THE CLASS THE WHOLE PRINTING DESIGN EXISTS FOR. Everything above it
/// renders documents and everything below it is one operating system's idea of a
/// printer; the hospital's code says "send these bytes there" and never learns
/// which.
/// </para>
/// <para>
/// NOTHING HERE THROWS FOR AN OFFLINE PRINTER. Every path returns a
/// <see cref="PrintDelivery"/>, including the ones that fail, because a printer
/// being off is the normal case this code was written for and the caller has
/// something specific to do about it. The only exceptions that escape are the
/// ones that mean a programming error — a null target, an unknown transport.
/// </para>
/// <para>
/// A TIMEOUT ON EVERY TRANSPORT, and that is not caution. A thermal printer that
/// has been unplugged leaves its switch answering TCP handshakes, so a socket
/// write to it blocks until the operating system gives up — which on a default
/// Windows stack is tens of seconds with a cashier watching. Better to say "the
/// printer did not answer in five seconds" and queue the job.
/// </para>
/// </remarks>
public sealed class Printers : IPrinterPort
{
    /// <summary>
    /// The RAW port every network printer listens on.
    /// </summary>
    /// <remarks>
    /// 9100 is the de facto standard (AppSocket/JetDirect). An address may
    /// override it as <c>host:port</c>, because multi-port print servers put the
    /// second and third printers on 9101 and 9102.
    /// </remarks>
    public const int RawPort = 9100;

    private readonly ILoggerPort? _logger;
    private readonly TimeSpan _timeout;

    public Printers(ILoggerPort? logger = null, TimeSpan? timeout = null)
    {
        _logger = logger;
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    /// <inheritdoc/>
    public async Task<PrintDelivery> SendAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(payload);

        if (!printer.IsEnabled)
        {
            return PrintDelivery.Failed($"The printer '{printer.Name}' is switched off in settings.");
        }

        if (payload.Bytes.Length == 0)
        {
            return PrintDelivery.Failed("There is nothing to print.");
        }

        // ONE LINKED TOKEN, so a caller's cancellation and the transport's own
        // deadline are the same thing to everything below. Without this each
        // transport grows its own stopwatch and they disagree.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        deadline.CancelAfter(_timeout);

        PrintDelivery delivery;

        try
        {
            delivery = printer.Transport switch
            {
                PrinterTransport.Tcp => await OverTcpAsync(printer, payload, deadline.Token)
                    .ConfigureAwait(false),
                PrinterTransport.Windows => OverWindows(printer, payload),
                PrinterTransport.Cups => await OverCupsAsync(printer, payload, deadline.Token)
                    .ConfigureAwait(false),
                PrinterTransport.Folder => await IntoFolderAsync(printer, payload, deadline.Token)
                    .ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(printer),
                    printer.Transport,
                    "That is not a transport this node knows how to reach a printer over."),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // THE DEADLINE, NOT THE CALLER. Reported as an offline printer
            // because that is what it almost always is, and the operator's next
            // step is the same either way.
            delivery = PrintDelivery.Failed(
                $"The printer '{printer.Name}' did not answer within "
                + _timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)
                + " seconds. It may be switched off.");
        }
        catch (IOException problem)
        {
            delivery = PrintDelivery.Failed($"The printer '{printer.Name}' refused the job: {problem.Message}");
        }
        catch (SocketException problem)
        {
            delivery = PrintDelivery.Failed($"Could not reach '{printer.Name}' at {printer.Address}: {problem.Message}");
        }

        _logger?.Log(
            delivery.Delivered ? LogLevel.Info : LogLevel.Warning,
            delivery.Delivered ? "print.delivered" : "print.failed",
            new Dictionary<string, object?>(5)
            {
                ["printer"] = printer.Name,
                ["transport"] = printer.Transport,
                ["kind"] = payload.Kind,
                ["bytes"] = payload.Bytes.Length,
                ["problem"] = delivery.Problem,
            });

        return delivery;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> DiscoverAsync(
        string transport,
        CancellationToken cancellationToken = default) =>
        transport switch
        {
            PrinterTransport.Windows => Task.FromResult(WindowsSpooler.Queues()),
            PrinterTransport.Cups => CupsQueuesAsync(cancellationToken),

            // A TCP ADDRESS IS NOT DISCOVERABLE and this will not scan the
            // network for one. A hospital LAN carries medical devices; sweeping
            // it for open ports is not something a receipts screen should do.
            _ => Task.FromResult<IReadOnlyList<string>>([]),
        };

    /// <summary>A socket straight at the printer's RAW port.</summary>
    private static async Task<PrintDelivery> OverTcpAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken)
    {
        var (host, port) = SplitAddress(printer.Address);

        if (host.Length == 0)
        {
            return PrintDelivery.Failed(
                $"'{printer.Address}' is not a printer address. It should look like 10.0.0.31 or 10.0.0.31:9100.");
        }

        using var client = new TcpClient();

        await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);

        var stream = client.GetStream();

        await stream.WriteAsync(payload.Bytes, cancellationToken).ConfigureAwait(false);

        // FLUSHED EXPLICITLY AND THEN CLOSED BY THE using. A thermal printer
        // starts printing as bytes arrive, so an unflushed tail is a receipt
        // missing its last lines — including, on a receipt, the total.
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        return PrintDelivery.Ok();
    }

    /// <summary>The Windows spooler, as RAW for a roll and TEXT for big paper.</summary>
    private static PrintDelivery OverWindows(PrinterTarget printer, PrintPayload payload)
    {
        if (payload.Kind == PrintPayload.PdfKind)
        {
            return PrintDelivery.Failed(
                "A Windows print queue cannot render a PDF on its own. Set this printer's paper to "
                + "A4 or A5 and the node will send it as text, or point it at a folder to keep the PDF.");
        }

        var datatype = payload.Kind == PrintPayload.EscPosKind ? "RAW" : "TEXT";
        var problem = WindowsSpooler.Send(printer.Address, payload.Bytes, payload.Title, datatype);

        return problem is null ? PrintDelivery.Ok() : PrintDelivery.Failed(problem);
    }

    /// <summary>
    /// A CUPS queue, through <c>lp</c>.
    /// </summary>
    /// <remarks>
    /// <c>-o raw</c> FOR ESC/POS AND NOT OTHERWISE. Raw tells CUPS to skip its
    /// filters and hand the bytes over, which is required for control codes and
    /// wrong for everything else: a PDF sent raw arrives at the printer as PDF
    /// source. Left to its filters, CUPS renders PDF and text properly on any
    /// queue it owns — which is why big paper needs no page-description code on
    /// this platform.
    /// </remarks>
    private static async Task<PrintDelivery> OverCupsAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "-d", printer.Address, "-t", payload.Title };

        if (payload.Kind == PrintPayload.EscPosKind)
        {
            arguments.Add("-o");
            arguments.Add("raw");
        }

        var (code, error) = await RunAsync("lp", arguments, payload.Bytes, cancellationToken)
            .ConfigureAwait(false);

        if (code == 0)
        {
            return PrintDelivery.Ok();
        }

        return PrintDelivery.Failed(
            error.Length > 0
                ? $"lp refused the job for '{printer.Address}': {error}"
                : $"lp refused the job for '{printer.Address}' (exit {code}).");
    }

    /// <summary>
    /// One file per job in a directory.
    /// </summary>
    /// <remarks>
    /// PRN-5's "save as PDF", and the only transport a test can assert against
    /// without hardware. The name carries the time and the document so a folder
    /// of them is readable in a file manager rather than a pile of GUIDs.
    /// </remarks>
    private static async Task<PrintDelivery> IntoFolderAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(printer.Address))
        {
            return PrintDelivery.Failed("This printer has no folder set.");
        }

        Directory.CreateDirectory(printer.Address);

        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Slug(payload.Title)}{payload.Extension}");

        var path = Path.Combine(printer.Address, name);

        await File.WriteAllBytesAsync(path, payload.Bytes, cancellationToken).ConfigureAwait(false);

        return PrintDelivery.Ok(path);
    }

    private static async Task<IReadOnlyList<string>> CupsQueuesAsync(CancellationToken cancellationToken)
    {
        var (code, output) = await RunAsync("lpstat", ["-e"], null, cancellationToken, wantOutput: true)
            .ConfigureAwait(false);

        if (code != 0)
        {
            return [];
        }

        var queues = new List<string>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var queue = line.Trim();

            if (queue.Length > 0)
            {
                queues.Add(queue);
            }
        }

        return queues;
    }

    /// <summary>
    /// Run a command, optionally feeding it bytes, and collect what it said.
    /// </summary>
    /// <remarks>
    /// ARGUMENTS AS A LIST AND NEVER A COMMAND STRING. A printer name comes out
    /// of the database and is typed by an operator; concatenated into a shell
    /// line, a queue called <c>front; rm -rf ~</c> is a command. ArgumentList
    /// passes each one as a single argv entry with no shell in between.
    /// </remarks>
    private static async Task<(int Code, string Text)> RunAsync(
        string command,
        IReadOnlyList<string> arguments,
        byte[]? input,
        CancellationToken cancellationToken,
        bool wantOutput = false)
    {
        var start = new ProcessStartInfo(command)
        {
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };

        try
        {
            if (!process.Start())
            {
                return (-1, $"Could not run {command}.");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, $"{command} is not installed on this machine.");
        }

        if (input is not null)
        {
            await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken).ConfigureAwait(false);
            await process.StandardInput.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);

            // CLOSED, SO THE COMMAND SEES END OF INPUT. Without this `lp` waits
            // for more bytes and the job never leaves.
            process.StandardInput.Close();
        }

        var reading = wantOutput
            ? process.StandardOutput.ReadToEndAsync(cancellationToken)
            : Task.FromResult("");

        var complaining = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        var text = wantOutput
            ? await reading.ConfigureAwait(false)
            : (await complaining.ConfigureAwait(false)).Trim();

        return (process.ExitCode, text);
    }

    /// <summary>Split <c>host</c> or <c>host:port</c>.</summary>
    private static (string Host, int Port) SplitAddress(string address)
    {
        var value = (address ?? "").Trim();

        if (value.Length == 0)
        {
            return ("", RawPort);
        }

        var colon = value.LastIndexOf(':');

        // LastIndexOf, and a digit check, because a bare IPv6 address is full of
        // colons and none of them is a port.
        if (colon > 0
            && int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is > 0 and <= 65535)
        {
            return (value[..colon].Trim('[', ']'), port);
        }

        return (value.Trim('[', ']'), RawPort);
    }

    private static string Slug(string title)
    {
        var slug = new System.Text.StringBuilder(title.Length);

        foreach (var character in title)
        {
            slug.Append(char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-');
        }

        return slug.ToString().Trim('-');
    }
}
