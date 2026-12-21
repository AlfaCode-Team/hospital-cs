using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Clinical.Application;

/// <summary>
/// Issuing a document, sending it to a printer, and recording both.
/// </summary>
/// <remarks>
/// <para>
/// THE ORDER OF THE FOUR STEPS IS THE WHOLE DESIGN, and each one is where it is
/// for a reason that cost something to learn:
/// </para>
/// <para>
/// 1. RESOLVE THE PRINTER FIRST, because its paper decides the layout width. A
/// card laid out for 48 columns and sent to a 58mm roll wraps every line.
/// </para>
/// <para>
/// 2. RECORD THE PRINT, in one transaction with the count of prior prints. The
/// copy number is printed ON the document, so it has to be known before anything
/// is rendered — and counted inside the transaction, or two clerks pressing
/// print at the same moment both read zero and both issue an original, which is
/// precisely the event PRN-4 exists to prevent.
/// </para>
/// <para>
/// 3. RENDER, at the resolved width, with the copy number in hand.
/// </para>
/// <para>
/// 4. QUEUE, THEN SEND. The bytes are parked in <c>node_print_queue</c> before
/// the socket is opened, not after it fails — so a node that is killed between
/// rendering and printing still has the document. This is what makes PRN-5's
/// "it never loses the sale" true rather than aspirational.
/// </para>
/// <para>
/// A FAILED DELIVERY LEAVES THE LOG ROW ALONE, and that is deliberate. The job
/// stays pending, so the paper is still coming and the copy number is still
/// spoken for. Only a PERSON abandoning the job voids the log — see
/// <see cref="AbandonAsync"/> — because only then is it true that the print did
/// not happen.
/// </para>
/// </remarks>
public sealed class PrintService : IPrintService
{
    /// <summary>
    /// The two <c>document</c> values this node writes.
    /// </summary>
    /// <remarks>
    /// NEITHER IS ON THE CLOUD YET, and that is a deliberate extension rather
    /// than a divergence. The cloud's seven documents are
    /// <c>receipt, invoice, lab_result, prescription, gate_pass, claim_form,
    /// shift_summary</c>. A card and a queue slip are reception's paper and the
    /// cloud has no screen that issues them; <c>document</c> is free text and
    /// read only as a COUNT, so a new value costs nothing on the other side.
    /// </remarks>
    public const string Card = "patient_card";

    public const string Slip = "visit_slip";

    /// <summary>
    /// The four the cloud also writes, spelled exactly as it spells them.
    /// </summary>
    /// <remarks>
    /// THE STRING IS THE JOIN BETWEEN THE TWO SYSTEMS. `hms_print_log.document`
    /// syncs, and the count of rows carrying one value is what decides whether
    /// the NEXT copy is stamped DUPLICATE — on either side. A branch that wrote
    /// `bill_receipt` here would issue a second original of a receipt the cloud
    /// had already printed, because neither would see the other's row.
    /// </remarks>
    public const string Receipt = "receipt";

    public const string Invoice = "invoice";

    public const string Prescription = "prescription";

    public const string ShiftSummary = "shift_summary";

    private readonly PatientRepository _patients;
    private readonly VisitRepository _visits;
    private readonly PrintLogRepository _prints;
    private readonly DocumentRepository _documents;
    private readonly SettingsRepository _settings;
    private readonly PrinterRegistry _printers;
    private readonly PrintQueue _queue;
    private readonly IPrinterPort _printer;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly IPermits _permits;
    private readonly string _branchCode;
    private readonly string? _branchId;

    public PrintService(
        PatientRepository patients,
        VisitRepository visits,
        PrintLogRepository prints,
        DocumentRepository documents,
        SettingsRepository settings,
        PrinterRegistry printers,
        PrintQueue queue,
        IPrinterPort printer,
        UnitOfWork work,
        AuditTrail audit,
        IPermits permits,
        string branchCode,
        string? branchId)
    {
        _patients = patients;
        _visits = visits;
        _prints = prints;
        _documents = documents;
        _settings = settings;
        _printers = printers;
        _queue = queue;
        _printer = printer;
        _work = work;
        _audit = audit;
        _permits = permits;
        _branchCode = branchCode;
        _branchId = branchId;
    }

    /// <summary>
    /// A patient's card.
    /// </summary>
    /// <remarks>
    /// VIEW, NOT CREATE, AND THAT IS THE RIGHT LEVEL. Printing a card shows the
    /// holder nothing they are not already entitled to see on the screen in
    /// front of them, so gating it above the screen itself would mean a clerk
    /// who can read a record cannot hand it to the patient. The LOG is what
    /// makes a reprint accountable, not the permission.
    /// </remarks>
    public async Task<PrintedDocumentDto> CardAsync(
        string patientId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("patients", AccessLevel.View);

        var patient = await _patients.FindAsync(patientId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("patient", patientId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            Card, patient.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.Card(
            settings,
            patient,
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PrintedDocumentDto> SlipAsync(
        string visitId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.View);

        var visit = await _visits.FindAsync(visitId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("visit", visitId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            Slip, visit.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.Slip(
            settings,

            // THE WAIT IS RECOMPUTED AT PRINT TIME, not carried from whatever
            // read loaded the queue. A slip handed over saying the patient
            // arrived four minutes ago when it was forty is worse than one
            // saying nothing.
            VisitRepository.Waiting(visit, _work.Instant),
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// A receipt for one payment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// GATED ON <c>billing</c> VIEW, which is the cloud's own gate on
    /// <c>GET /payments/{id}/receipt</c>. Reprinting a receipt shows the holder
    /// nothing they were not handed the first time, and a cashier who cannot
    /// reissue one is a cashier writing it out by hand.
    /// </para>
    /// <para>
    /// KEYED ON THE PAYMENT AND NOT THE BILL. A part-paid bill has several
    /// receipts and each is a separate document with its own copy count — which
    /// is the whole reason item 2 of the change requests and this one arrive
    /// together. Keying on the bill would stamp the second payment's receipt
    /// DUPLICATE because the first had been printed.
    /// </para>
    /// </remarks>
    public async Task<PrintedDocumentDto> ReceiptAsync(
        string paymentId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("billing", AccessLevel.View);

        var payment = await _documents.PaymentAsync(paymentId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("payment", paymentId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            Receipt, payment.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.Receipt(
            settings,
            payment,
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// An invoice for a bill — what is owed, before anything is paid.
    /// </summary>
    /// <remarks>
    /// THE DUPLICATE COUNT IS KEPT UNDER <c>invoice</c> AND NOT <c>receipt</c>,
    /// so printing an invoice and then a receipt for the same visit produces two
    /// originals rather than an original and a copy. They are different
    /// documents making different claims.
    /// </remarks>
    public async Task<PrintedDocumentDto> InvoiceAsync(
        string billId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("billing", AccessLevel.View);

        var bill = await _documents.BillAsync(billId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("bill", billId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            Invoice, bill.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.Invoice(
            settings,
            bill,
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// A prescription slip, for the patient to carry to the pharmacy.
    /// </summary>
    /// <remarks>
    /// GATED ON <c>pos</c> VIEW, which is the cloud's gate on
    /// <c>GET /prescriptions/{id}</c>. The pharmacy holds it outright and the
    /// front desk holds <c>create</c>, so both can reprint a slip a patient has
    /// lost between the consulting room and the dispensary — which is the
    /// journey the slip exists for.
    /// </remarks>
    public async Task<PrintedDocumentDto> PrescriptionAsync(
        string prescriptionId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("pos", AccessLevel.View);

        var prescription = await _documents
            .PrescriptionAsync(prescriptionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw Missing("prescription", prescriptionId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            Prescription, prescription.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.Prescription(
            settings,
            prescription,
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// A till's shift summary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE REPORT PRINTER, NOT THE TILL ROLL. A shift summary is signed by two
    /// people and filed, so it wants the sheet of paper
    /// <see cref="PrinterRole.Report"/> names — and falls back to whatever is
    /// configured when a branch has only one printer.
    /// </para>
    /// <para>
    /// GATED ON <c>reports</c> VIEW, where a cashier sits at <c>V</c>: she may
    /// print the summary of a till and not alter it. This node cannot alter one
    /// in any case — it has no till lifecycle, and the three shift actions are
    /// refused by <c>ActionPlanner.Policy</c> — so the summary is a reprint of
    /// what the cloud reconciled.
    /// </para>
    /// </remarks>
    public async Task<PrintedDocumentDto> ShiftSummaryAsync(
        string shiftId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("reports", AccessLevel.View);

        var shift = await _documents.ShiftAsync(shiftId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("shift", shiftId);

        var settings = await _settings.LoadAsync(_branchId, cancellationToken).ConfigureAwait(false);

        var target = await _printers
            .ForRoleAsync(PrinterRole.Report, cancellationToken)
            .ConfigureAwait(false);

        var (logId, copy, printedAt) = await RecordAsync(
            ShiftSummary, shift.Id, target?.Name, caller, cancellationToken).ConfigureAwait(false);

        var document = DocumentBuilder.ShiftSummary(
            settings,
            shift,
            copy,
            _branchCode,
            printedAt,
            caller.Username ?? "",
            target?.Columns ?? EscPos.Roll80Width);

        return await DeliverAsync(document, logId, target, caller, printedAt, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PrintQueueDto> WaitingAsync(
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        // THE LOWEST GATE EVERY DESK ROLE HOLDS. A cashier whose receipt did not
        // print has to be able to see that it is waiting and press retry;
        // putting the queue behind 'admin' would mean fetching an administrator
        // to print a receipt, which is how a branch ends up writing them by
        // hand. Discarding one is the accountable act, and that IS behind admin.
        permit.Require("patients", AccessLevel.View);

        var jobs = await _queue.PendingAsync(50, cancellationToken).ConfigureAwait(false);
        var printers = await _printers.AllAsync(cancellationToken).ConfigureAwait(false);

        var names = new Dictionary<string, string>(printers.Count, StringComparer.Ordinal);

        foreach (var printer in printers)
        {
            names[printer.Id] = printer.Name;
        }

        var listed = new List<PrintJobDto>(jobs.Count);

        foreach (var job in jobs)
        {
            listed.Add(new PrintJobDto
            {
                Id = job.Id,
                Document = job.Document,
                DocumentId = job.DocumentId,
                Copy = job.Copy,
                Printer = job.PrinterId is not null && names.TryGetValue(job.PrinterId, out var name)
                    ? name
                    : null,
                Attempts = job.Attempts,
                LastError = job.LastError,
                QueuedAt = job.QueuedAt,
                QueuedBy = job.QueuedBy,
            });
        }

        return new PrintQueueDto { Waiting = listed.Count, Jobs = listed };
    }

    /// <summary>
    /// Try a waiting document again.
    /// </summary>
    /// <remarks>
    /// THE STORED BYTES ARE RESENT AND NOTHING IS RE-RENDERED. Rendering again
    /// would re-read a record that may have been corrected in between, so the
    /// paper that finally came out would not be the document the clerk read
    /// aloud — and its copy number would be wrong, because the log already
    /// counts this print.
    /// </remarks>
    public async Task<PrintedDocumentDto> RetryAsync(
        string jobId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("patients", AccessLevel.View);

        var job = await _queue.FindAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw Missing("print job", jobId);

        if (job.State != PrintJob.Pending)
        {
            throw new ServiceException(
                "print.not_waiting",
                job.State == PrintJob.Delivered
                    ? "That document has already printed."
                    : "That document was given up on. Print it again from the patient's record.",
                layer: "service.hospital.print",
                context: new Dictionary<string, object?>(1) { ["state"] = job.State },
                status: ActionStatus.Invalid);
        }

        var target = job.PrinterId is null
            ? null
            : await _printers.FindAsync(job.PrinterId, cancellationToken).ConfigureAwait(false);

        // THE ROLE IS THE FALLBACK, NOT THE RECORDED PRINTER. A receipt queued
        // for a printer that has since been deleted or re-addressed should go to
        // whatever takes receipts now, because the operator's intent was "print
        // this", not "print this on that specific machine".
        target ??= await _printers.ForRoleAsync(PrinterRole.Receipt, cancellationToken)
            .ConfigureAwait(false);

        if (target is null)
        {
            return Undelivered(job, "There is still no printer set up for this document.");
        }

        var delivery = await _printer
            .SendAsync(target, job.ToPayload(), cancellationToken)
            .ConfigureAwait(false);

        await _printers.RecordAsync(target.Id, delivery.Delivered, delivery.Problem, cancellationToken)
            .ConfigureAwait(false);

        if (delivery.Delivered)
        {
            await _queue.DeliveredAsync(job.Id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _queue
                .FailedAsync(job.Id, delivery.Problem ?? "The printer refused the job.", cancellationToken)
                .ConfigureAwait(false);
        }

        return new PrintedDocumentDto
        {
            Document = job.Document,
            DocumentId = job.DocumentId,
            Copy = job.Copy,
            IsDuplicate = job.Copy > 1,
            BranchCode = _branchCode,
            PrintedAt = LocalStore.Stamp(_work.Instant),
            PrintedBy = caller.Username ?? "",
            Delivered = delivery.Delivered,
            Problem = delivery.Problem,
            Printer = target.Name,
            JobId = delivery.Delivered ? null : job.Id,
            SavedTo = delivery.Path,
        };
    }

    /// <summary>
    /// Give up on a waiting document, and release its copy number.
    /// </summary>
    /// <remarks>
    /// <para>
    /// BOTH HALVES, IN ONE TRANSACTION, AND THIS IS THE METHOD THE WHOLE
    /// DELIVERY DESIGN TURNS ON. The queue row is abandoned and the
    /// <c>hms_print_log</c> row is VOIDED, because a document that will never
    /// reach paper is a print that did not happen.
    /// </para>
    /// <para>
    /// WITHOUT THE VOID, THE NEXT ATTEMPT COMES OUT STAMPED DUPLICATE for a
    /// document the patient never received. On a receipt that is a dispute with
    /// the cashier; on a patient card it is merely confusing. Erring the other
    /// way — never counting a print until it is delivered — would let somebody
    /// turn a reprint back into an original by unplugging the printer, which is
    /// the fraud PRN-4 is written against.
    /// </para>
    /// <para>
    /// ADMIN, BECAUSE IT IS THE ACCOUNTABLE HALF. Anybody may retry; discarding
    /// the hospital's record of a document is an administrator's act and is
    /// audited by name.
    /// </para>
    /// </remarks>
    public async Task<bool> AbandonAsync(
        string jobId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("admin", AccessLevel.All);

        var job = await _queue.FindAsync(jobId, cancellationToken).ConfigureAwait(false);

        if (job is null || job.State != PrintJob.Pending)
        {
            return false;
        }

        await _work.WriteAsync(
            caller.UserId,
            async stamp =>
            {
                await _queue.AbandonAsync(job.Id, cancellationToken).ConfigureAwait(false);

                if (job.PrintLogId is not null)
                {
                    await _prints
                        .VoidAsync(
                            job.PrintLogId,
                            "Given up on before it reached paper.",
                            stamp,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(
            "print.abandoned",
            "print_job",
            job.Id,
            caller.UserId,
            caller.Username,
            new Dictionary<string, object?>(3)
            {
                ["document"] = job.Document,
                ["documentId"] = job.DocumentId,
                ["copy"] = job.Copy.ToString(CultureInfo.InvariantCulture),
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Park the bytes, then try to print them.
    /// </summary>
    /// <remarks>
    /// QUEUED BEFORE THE SOCKET IS OPENED. Queuing after a failure would lose
    /// the document if the node were killed mid-send, and that window is exactly
    /// when a printer problem is most likely to be accompanied by somebody
    /// pulling a plug.
    /// </remarks>
    private async Task<PrintedDocumentDto> DeliverAsync(
        PrintableDocument document,
        string logId,
        PrinterTarget? target,
        Caller caller,
        string printedAt,
        CancellationToken cancellationToken)
    {
        if (target is null)
        {
            // NOTHING IS QUEUED AND THE LOG STANDS. There is no printer to wait
            // for, so a queue entry would wait for ever; and the console will
            // offer the browser's own print dialogue for these lines, which
            // does produce paper. Counting the copy is the safe direction: a
            // false DUPLICATE is a confused patient, a false ORIGINAL is a
            // second first copy of a document somebody can present as new.
            return Preview(
                document,
                printedAt,
                caller,
                null,
                "No printer is set up on this computer yet. Use 'Print with this computer' below, "
                + "or add a printer in This node → Printers.");
        }

        var payload = document.PayloadFor(target);

        var jobId = await _queue.AddAsync(
            new PrintJob
            {
                PrintLogId = logId,
                PrinterId = target.Id,
                Document = document.Document,
                DocumentId = document.DocumentId,
                Copy = document.Copy,
                Kind = payload.Kind,
                Payload = payload.Bytes,
                State = PrintJob.Pending,
                QueuedAt = printedAt,
                QueuedBy = caller.UserId,
            },
            cancellationToken).ConfigureAwait(false);

        var delivery = await _printer.SendAsync(target, payload, cancellationToken).ConfigureAwait(false);

        await _printers.RecordAsync(target.Id, delivery.Delivered, delivery.Problem, cancellationToken)
            .ConfigureAwait(false);

        if (delivery.Delivered)
        {
            await _queue.DeliveredAsync(jobId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _queue
                .FailedAsync(jobId, delivery.Problem ?? "The printer refused the job.", cancellationToken)
                .ConfigureAwait(false);
        }

        return Preview(
            document,
            printedAt,
            caller,
            target.Name,
            delivery.Problem,
            delivery.Delivered,
            delivery.Delivered ? null : jobId,
            delivery.Path);
    }

    private PrintedDocumentDto Preview(
        PrintableDocument document,
        string printedAt,
        Caller caller,
        string? printer,
        string? problem,
        bool delivered = false,
        string? jobId = null,
        string? savedTo = null) =>
        new()
        {
            Document = document.Document,
            DocumentId = document.DocumentId,
            IsDuplicate = document.IsDuplicate,
            Copy = document.Copy,
            BranchCode = _branchCode,
            PrintedAt = printedAt,
            PrintedBy = caller.Username ?? "",
            Width = document.Width,
            Lines = document.Lines,
            Delivered = delivered,
            Problem = problem,
            Printer = printer,
            JobId = jobId,
            SavedTo = savedTo,
        };

    private static PrintedDocumentDto Undelivered(PrintJob job, string problem) =>
        new()
        {
            Document = job.Document,
            DocumentId = job.DocumentId,
            Copy = job.Copy,
            IsDuplicate = job.Copy > 1,
            Delivered = false,
            Problem = problem,
            JobId = job.Id,
        };

    /// <summary>
    /// Count the prior prints, write this one, and return which copy it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE COUNT AND THE INSERT ARE ONE TRANSACTION. Counted outside it, two
    /// clerks pressing print at the same moment both read zero and both issue
    /// an original — which is precisely the event PRN-4 exists to prevent.
    /// </para>
    /// <para>
    /// A FAILED LOG FAILS THE PRINT, unlike the audit trail, and the difference
    /// is worth stating. An audit line is a record ABOUT an act that already
    /// happened, so losing it must not undo the act; here the log IS what makes
    /// the next print a duplicate, so printing without it would hand out a
    /// second original and call it a first.
    /// </para>
    /// </remarks>
    private async Task<(string LogId, int Copy, string At)> RecordAsync(
        string document,
        string documentId,
        string? printer,
        Caller caller,
        CancellationToken cancellationToken)
    {
        var logId = UnitOfWork.NewId();

        var copy = await _work.WriteAsync(
            caller.UserId,
            async stamp =>
            {
                var already = await _prints
                    .CountAsync(document, documentId, cancellationToken)
                    .ConfigureAwait(false);

                await _prints
                    .InsertAsync(
                        logId,
                        document,
                        documentId,
                        isDuplicate: already > 0,
                        printer,
                        stamp,
                        cancellationToken)
                    .ConfigureAwait(false);

                return already + 1;
            },
            cancellationToken).ConfigureAwait(false);

        if (copy > 1)
        {
            // ONLY THE REPRINT IS AUDITED. Every print is already in
            // hms_print_log; an audit line for the first one would duplicate it
            // and bury the one event somebody actually looks for — "who printed
            // a second copy of this, and when".
            await _audit.RecordAsync(
                document == Card ? "patient_card.reprinted" : "visit_slip.reprinted",
                document == Card ? "patient" : "visit",
                documentId,
                caller.UserId,
                caller.Username,
                new Dictionary<string, object?>(1)
                {
                    ["copy"] = copy.ToString(CultureInfo.InvariantCulture),
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return (logId, copy, LocalStore.Stamp(_work.Instant));
    }

    private static ServiceException Missing(string what, string id) =>
        new(
            what.Replace(' ', '_') + ".not_found",
            $"There is no {what} with that id on this node.",
            layer: "service.hospital.print",
            context: new Dictionary<string, object?>(1) { ["id"] = id },
            status: ActionStatus.NotFound);

    private Task<Permit> Permit(Caller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return _permits.ForAsync(caller, cancellationToken);
    }
}
