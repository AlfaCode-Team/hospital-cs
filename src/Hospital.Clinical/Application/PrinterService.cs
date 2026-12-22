using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Clinical.Application;

/// <summary>
/// Setting up this computer's printers.
/// </summary>
/// <remarks>
/// <para>
/// EVERY METHOD IS ADMIN, AND NOT BECAUSE HARDWARE FEELS TECHNICAL. A printer's
/// address decides where the hospital's receipts come out: pointed at a machine
/// in another office, every receipt prints somewhere nobody is standing, and
/// pointed at a folder, they stop printing at all while still being logged as
/// issued. That is a money-handling setting wearing a technician's clothes.
/// </para>
/// <para>
/// IT IS AUDITED BY NAME for the same reason. <c>hms_print_log.printer</c>
/// records which printer took each document, so a change here is what makes a
/// past record mean something different — and "who re-addressed the receipt
/// printer, and when" is the question that follows a missing receipt.
/// </para>
/// </remarks>
public sealed class PrinterService : IPrinterService
{
    private readonly PrinterRegistry _printers;
    private readonly SettingsRepository _settings;
    private readonly IPrinterPort _printer;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly IPermits _permits;
    private readonly string? _branchId;

    public PrinterService(
        PrinterRegistry printers,
        SettingsRepository settings,
        IPrinterPort printer,
        UnitOfWork work,
        AuditTrail audit,
        IPermits permits,
        string? branchId)
    {
        _printers = printers;
        _settings = settings;
        _printer = printer;
        _work = work;
        _audit = audit;
        _permits = permits;
        _branchId = branchId;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<PrinterDto>> ListAsync(
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        await Require(caller, AccessLevel.View, cancellationToken).ConfigureAwait(false);

        var printers = await _printers.AllAsync(cancellationToken).ConfigureAwait(false);
        var listed = new List<PrinterDto>(printers.Count);

        foreach (var printer in printers)
        {
            listed.Add(Describe(printer));
        }

        return listed;
    }

    /// <summary>
    /// Add a printer or change one.
    /// </summary>
    /// <remarks>
    /// VALIDATED HERE AND NOT ONLY IN THE BROWSER, because the three fields that
    /// can be wrong are the three that fail silently. An unknown transport makes
    /// every print throw; an unknown paper lays a receipt out at the wrong
    /// width; and a TCP address with no host in it is a printer that can never
    /// be reached, reported as "offline" for ever.
    /// </remarks>
    public async Task<PrinterDto> SaveAsync(
        SavePrinterRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await Require(caller, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        var problems = new Dictionary<string, string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            problems["name"] = "Give this printer a name staff will recognise.";
        }

        if (!PrinterRole.Known(request.Role))
        {
            problems["role"] = "Choose what this printer is for.";
        }

        if (!PrinterTransport.Known(request.Transport))
        {
            problems["transport"] = "Choose how this node reaches the printer.";
        }

        if (!PaperKind.Known(request.Paper))
        {
            problems["paper"] = "Choose the paper this printer holds.";
        }

        // THE MODEL IS OPTIONAL AND THE EMPTY VALUE IS NOT A MISTAKE. A printer
        // saved by an older console, or by a script, says nothing about its make
        // and must still save; it is then the fallback, which behaves as this
        // node always did. A model that is merely UNKNOWN is a different thing —
        // a typo or a console from a newer build — and refusing it is what stops
        // a row that silently cuts with the wrong command.
        if (request.Model.Length > 0 && !PrinterModel.Known(request.Model))
        {
            problems["model"] = "That is not a printer this build knows. Choose one from the list.";
        }

        if (string.IsNullOrWhiteSpace(request.Address))
        {
            problems["address"] = request.Transport switch
            {
                PrinterTransport.Tcp => "Give the printer's address, like 10.0.0.31 or 10.0.0.31:9100.",
                PrinterTransport.Folder => "Give the folder to write documents into.",
                _ => "Give the name of the print queue.",
            };
        }

        if (problems.Count > 0)
        {
            throw new ServiceException(
                "printer.invalid",
                "That printer cannot be saved yet.",
                layer: "service.hospital.printer",
                context: new Dictionary<string, object?>(1) { ["fields"] = problems },
                status: ActionStatus.Invalid);
        }

        var existing = string.IsNullOrWhiteSpace(request.Id)
            ? null
            : await _printers.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);

        var saved = await _printers.SaveAsync(
            new PrinterTarget
            {
                Id = existing?.Id ?? "",
                Name = request.Name,
                Role = request.Role,
                Transport = request.Transport,
                Address = request.Address,
                Paper = request.Paper,
                Model = request.Model.Length > 0 ? request.Model : PrinterModel.Fallback,
                IsDefault = request.IsDefault,
                IsEnabled = request.IsEnabled,
                CutPaper = request.CutPaper,
                OpenDrawer = request.OpenDrawer,
            },
            cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(
            existing is null ? "printer.added" : "printer.changed",
            "printer",
            saved.Id,
            caller.UserId,
            caller.Username,
            new Dictionary<string, object?>(4)
            {
                ["name"] = saved.Name,
                ["role"] = saved.Role,
                ["transport"] = saved.Transport,

                // THE ADDRESS IS IN THE AUDIT LINE ON PURPOSE. It is the field
                // whose change makes receipts appear somewhere else, so the old
                // and new values are the whole point of the record.
                ["address"] = saved.Address,
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Re-read, so the response carries the row as stored rather than as
        // requested — including which printer ended up the default after the
        // registry unset the others.
        var stored = await _printers.FindAsync(saved.Id, cancellationToken).ConfigureAwait(false);

        return Describe(stored ?? saved);
    }

    /// <inheritdoc/>
    public async Task<bool> RemoveAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        await Require(caller, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        var printer = await _printers.FindAsync(id, cancellationToken).ConfigureAwait(false);

        if (printer is null)
        {
            return false;
        }

        var removed = await _printers.RemoveAsync(id, cancellationToken).ConfigureAwait(false);

        if (removed)
        {
            await _audit.RecordAsync(
                "printer.removed",
                "printer",
                id,
                caller.UserId,
                caller.Username,
                new Dictionary<string, object?>(2)
                {
                    ["name"] = printer.Name,
                    ["address"] = printer.Address,
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> DiscoverAsync(
        string transport,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        await Require(caller, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        if (!PrinterTransport.Known(transport))
        {
            return [];
        }

        return await _printer.DiscoverAsync(transport, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Print a page that proves a printer works.
    /// </summary>
    /// <remarks>
    /// NOT LOGGED IN <c>hms_print_log</c>, which is the one deliberate omission
    /// in this file. That table is the hospital's record of documents it issued,
    /// and a test page is not a document — logging it would put rows with no
    /// patient and no visit into the evidence trail a dispute is settled from,
    /// and a printer being tested twice would appear as a DUPLICATE of nothing.
    /// It IS audited, because somebody sending paper out of a printer is worth
    /// recording.
    /// </remarks>
    public async Task<PrintedDocumentDto> TestAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        await Require(caller, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        var target = await _printers.FindAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new ServiceException(
                "printer.not_found",
                "There is no printer with that id on this node.",
                layer: "service.hospital.printer",
                context: new Dictionary<string, object?>(1) { ["id"] = id },
                status: ActionStatus.NotFound);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);
        var at = LocalStore.Stamp(_work.Instant);

        var document = DocumentBuilder.TestPage(settings, target, at, caller.Username ?? "");
        var payload = document.PayloadFor(target);

        var delivery = await _printer.SendAsync(target, payload, cancellationToken).ConfigureAwait(false);

        await _printers.RecordAsync(target.Id, delivery.Delivered, delivery.Problem, cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
            "printer.tested",
            "printer",
            target.Id,
            caller.UserId,
            caller.Username,
            new Dictionary<string, object?>(2)
            {
                ["name"] = target.Name,
                ["delivered"] = delivery.Delivered ? "1" : "0",
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new PrintedDocumentDto
        {
            Document = document.Document,
            DocumentId = document.DocumentId,
            Copy = 1,
            BranchCode = settings.Name,
            PrintedAt = at,
            PrintedBy = caller.Username ?? "",
            Width = document.Width,
            Lines = document.Lines,
            Delivered = delivery.Delivered,
            Problem = delivery.Problem,
            Printer = target.Name,
            SavedTo = delivery.Path,
        };
    }

    /// <summary>
    /// A printer's row, as a screen reads it.
    /// </summary>
    /// <remarks>
    /// THE MODEL IS RESOLVED HERE AND NOT PASSED THROUGH. A row stored before
    /// the column existed, or by a build that knew a model this one does not,
    /// is described as the model it will actually be printed with — so the
    /// settings screen cannot show a make that the next receipt will ignore.
    /// </remarks>
    private static PrinterDto Describe(PrinterTarget printer)
    {
        var model = PrinterModel.Of(printer.Model);

        return new PrinterDto
        {
            Id = printer.Id,
            Name = printer.Name,
            Role = printer.Role,
            Transport = printer.Transport,
            Address = printer.Address,
            Paper = printer.Paper,
            Model = model.Id,
            ModelLabel = model.Label,
            HasCutter = model.Cut != CutCommand.None,
            HasDrawer = model.HasDrawer,
            Width = printer.Columns,
            IsDefault = printer.IsDefault,
            IsEnabled = printer.IsEnabled,
            CutPaper = printer.CutPaper,
            OpenDrawer = printer.OpenDrawer,
            LastOkAt = printer.LastOkAt,
            LastError = printer.LastError,
            LastErrorAt = printer.LastErrorAt,
        };
    }

    private async Task Require(Caller caller, string level, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("admin", level);
    }
}
