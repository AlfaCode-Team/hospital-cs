using System;
using System.Collections.Generic;
using System.Globalization;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Clinical.Application;

/// <summary>
/// Laying out what reception prints.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S <c>DocumentBuilder</c>, FOR THIS NODE'S DOCUMENTS. That one
/// renders the seven documents a cashier's screen issues; this one renders the
/// two a reception desk does, plus a test page. The shape is deliberately the
/// same — a shared header, one <see cref="EscPos"/> pass, the
/// <see cref="PrintableDocument"/> envelope out — so that when billing, lab and
/// pharmacy arrive here their documents are additions to this file rather than a
/// second way of printing.
/// </para>
/// <para>
/// WIDTH IS PASSED IN, NOT ASSUMED. The same card is laid out at 32 characters
/// for a 58mm roll, 48 for an 80mm one and 80 for A4, and nothing in the layout
/// below mentions a number — every line is either centred, a rule across the
/// paper, or a label-and-value pair that <see cref="EscPos.Pair"/> spaces out.
/// That is what lets one layout serve a till roll and a sheet of A4.
/// </para>
/// <para>
/// STATELESS, SO IT IS A STATIC CLASS. It holds no repository and reads no
/// database: everything it needs is handed to it, which is what makes every
/// document in it testable by calling it.
/// </para>
/// <para>
/// NOTHING HERE CUTS THE PAPER OR OPENS THE DRAWER, and that moved out of this
/// file deliberately. Both are instructions to one particular printer rather
/// than things a document says — the same receipt goes to a 58mm printer with no
/// cutter, onto A5 when the thermal printer has died, into a PDF and onto a
/// screen. While the cut was rendered in here it was sent on every one of them
/// and the printer's own "cut the paper" and "open the cash drawer" settings
/// decided nothing. <see cref="PrintableDocument.PayloadFor"/> appends them now,
/// because that is the one place that knows which printer this copy is for.
/// </para>
/// </remarks>
public static class DocumentBuilder
{
    /// <summary>
    /// A patient's card — the number they bring back next time.
    /// </summary>
    /// <remarks>
    /// THE PATIENT NUMBER IS THE DOCUMENT. Everything else on the card is there
    /// to prove the card is theirs; the number is what reception types next
    /// time, so it is printed large, alone, and away from anything that could be
    /// mistaken for it. It is deliberately NOT next to the national id.
    /// </remarks>
    public static PrintableDocument Card(
        HospitalSettings settings,
        PatientDto patient,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(patient);

        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Line("PATIENT CARD").Align("left");

        Duplicate(printer, copy);

        printer.Feed();
        printer.Align("center").Big(true).Line(patient.PatientNo).Big(false).Align("left");
        printer.Feed();
        printer.Rule();

        printer.Pair("Name", patient.FullName);

        if (!string.IsNullOrWhiteSpace(patient.Sex))
        {
            printer.Pair("Sex", Sentence(patient.Sex));
        }

        var age = Age(patient);

        if (age.Length > 0)
        {
            printer.Pair("Age", age);
        }

        if (!string.IsNullOrWhiteSpace(patient.Phone))
        {
            printer.Pair("Phone", patient.Phone);
        }

        if (!string.IsNullOrWhiteSpace(patient.NextOfKinName))
        {
            printer.Pair("Next of kin", patient.NextOfKinName);
        }

        printer.Rule();
        Footer(printer, branchCode, printedAt, printedBy);

        printer.Feed();
        printer.Align("center").Line("Please bring this card on every visit.").Align("left");

        return Finish(printer, PrintService.Card, patient.Id, copy);
    }

    /// <summary>
    /// A visit slip — where this patient is going, and what they are waiting for.
    /// </summary>
    /// <remarks>
    /// THE WAIT IS PRINTED AS A CLOCK TIME AND NOT A DURATION. "Waiting 4
    /// minutes" is false the moment it leaves the printer and reads as a
    /// promise; "Arrived 09:14" stays true all morning and is what a nurse
    /// actually needs in order to see who has been there longest.
    /// </remarks>
    public static PrintableDocument Slip(
        HospitalSettings settings,
        VisitDto visit,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(visit);

        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Line("VISIT SLIP").Align("left");

        Duplicate(printer, copy);

        printer.Feed();
        printer.Align("center").Big(true).Line(visit.VisitNo).Big(false).Align("left");
        printer.Feed();
        printer.Rule();

        printer.Pair("Patient", visit.PatientName);
        printer.Pair("Patient no.", visit.PatientNo);
        printer.Pair("Visit type", Blank(visit.TypeLabel, visit.Type));

        printer.Rule();

        // WHERE THEY ARE GOING, IN THE LARGEST TYPE ON THE PAGE. The slip is
        // read by somebody standing up, holding it at arm's length, looking for
        // one word: which room.
        printer.Align("center").Big(true)
            .Line(Blank(visit.StatusLabel, visit.Status).ToUpperInvariant())
            .Big(false).Align("left");

        var triage = visit.Vitals?.TriageCategory;

        if (!string.IsNullOrWhiteSpace(triage))
        {
            printer.Align("center").Line("Triage: " + Sentence(triage)).Align("left");
        }

        printer.Feed();

        if (!string.IsNullOrWhiteSpace(visit.Complaint))
        {
            printer.Line("Complaint: " + visit.Complaint);
            printer.Feed();
        }

        printer.Rule();
        printer.Pair("Arrived", Readable(visit.CreatedAt));
        Footer(printer, branchCode, printedAt, printedBy);

        return Finish(printer, PrintService.Slip, visit.Id, copy);
    }

    /// <summary>
    /// A receipt — proof that money changed hands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// FR-9.7, and the cloud's <c>DocumentBuilder::receipt()</c> line for line.
    /// A patient who pays at a branch and a patient who pays at head office are
    /// holding the same piece of paper, which is the only way a hospital can
    /// answer a query about one of them months later.
    /// </para>
    /// <para>
    /// THE BALANCE IS PRINTED WHETHER OR NOT THERE IS ONE. A receipt that simply
    /// omits it when zero makes a patient wonder; one that says "BALANCE UGX 0"
    /// ends the conversation. That matters more here than on the cloud, because
    /// part payment is exactly what the branch takes all day.
    /// </para>
    /// <para>
    /// THE DRAWER IS NOT KICKED HERE. <see cref="PrintableDocument.PayloadFor"/>
    /// decides that from the printer's own settings, because a cash drawer is a
    /// property of the till and not of the document — a receipt reprinted to a
    /// PDF must not open a drawer in another room.
    /// </para>
    /// </remarks>
    public static PrintableDocument Receipt(
        HospitalSettings settings,
        PaymentDocument payment,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(payment);

        var bill = payment.Bill;
        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Line("RECEIPT").Align("left");

        Duplicate(printer, copy);

        printer.Feed();
        printer.Pair("Receipt", payment.ReceiptNo);
        printer.Pair("Date", Readable(payment.PaidAt));

        if (!string.IsNullOrWhiteSpace(bill.PatientName))
        {
            printer.Pair("Patient", bill.PatientName);
        }

        if (!string.IsNullOrWhiteSpace(bill.PatientNo))
        {
            printer.Pair("Patient no.", bill.PatientNo);
        }

        printer.Pair("Bill", bill.BillNo);
        printer.Rule();

        Lines(printer, bill);

        printer.Rule();
        printer.Bold(true).Pair("TOTAL", Money(bill.Total)).Bold(false);
        printer.Pair("Paid now", Money(payment.Amount));

        // CASH AND CHANGE ONLY WHERE THERE WAS ANY. A transfer has no tendered
        // amount, and "Change UGX 0" on a mobile-money receipt invites the
        // question of where the change went.
        if (payment.Tendered is int tendered)
        {
            printer.Pair("Cash", Money(tendered));
            printer.Pair("Change", Money(payment.ChangeGiven ?? 0));
        }

        printer.Pair("Paid to date", Money(bill.Paid));
        printer.Bold(true).Pair("BALANCE", Money(bill.Balance)).Bold(false);

        printer.Rule();
        Footer(printer, branchCode, printedAt, printedBy);

        if (settings.Footer.Length > 0)
        {
            printer.Feed();
            printer.Align("center").Line(settings.Footer).Align("left");
        }


        return Finish(printer, PrintService.Receipt, payment.Id, copy);
    }

    /// <summary>
    /// An invoice — what is owed, before anything is paid.
    /// </summary>
    /// <remarks>
    /// THE DIFFERENCE FROM A RECEIPT IS NOT COSMETIC, and the cloud says so in
    /// the same words: an invoice carries no receipt number, because nothing has
    /// been paid. A document that looked like a receipt but recorded no payment
    /// would be a patient holding proof of a payment they never made — so this
    /// one ends by saying, in as many words, that it is not a receipt.
    /// </remarks>
    public static PrintableDocument Invoice(
        HospitalSettings settings,
        BillDocument bill,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(bill);

        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Bold(true).Line("INVOICE").Bold(false).Align("left");

        // PRN-4 APPLIES HERE FOR A SHARPER REASON THAN ON A RECEIPT: two copies
        // of one invoice in a payer's hands is two claims, unless one of them
        // says it is a copy.
        Duplicate(printer, copy);

        printer.Feed();
        printer.Pair("Bill", bill.BillNo);
        printer.Pair("Date", Readable(bill.CreatedAt));

        if (!string.IsNullOrWhiteSpace(bill.PatientName))
        {
            printer.Pair("Patient", bill.PatientName);
        }

        if (!string.IsNullOrWhiteSpace(bill.PatientNo))
        {
            printer.Pair("Patient no.", bill.PatientNo);
        }

        printer.Rule();

        Lines(printer, bill);

        printer.Rule();
        printer.Bold(true).Pair("TOTAL", Money(bill.Total)).Bold(false);
        printer.Pair("Already paid", Money(bill.Paid));
        printer.Bold(true).Pair("DUE", Money(bill.Balance)).Bold(false);

        printer.Rule();
        Footer(printer, branchCode, printedAt, printedBy);

        printer.Feed();
        printer.Align("center").Line("This is not a receipt.").Align("left");

        return Finish(printer, PrintService.Invoice, bill.Id, copy);
    }

    /// <summary>
    /// A prescription slip — what the patient carries to the pharmacy.
    /// </summary>
    /// <remarks>
    /// THE MEDICINE'S NAME IS BOLD AND ALONE ON ITS LINE, with the dose indented
    /// under it. A pharmacist reads down a column of names looking for one; a
    /// name buried mid-line between a dose and a duration is the layout that
    /// produces the wrong box.
    /// </remarks>
    public static PrintableDocument Prescription(
        HospitalSettings settings,
        PrescriptionDocument prescription,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(prescription);

        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Bold(true).Line("PRESCRIPTION").Bold(false).Align("left");

        Duplicate(printer, copy);

        printer.Feed();
        printer.Pair("Patient", prescription.PatientName ?? "");

        if (!string.IsNullOrWhiteSpace(prescription.PatientNo))
        {
            printer.Pair("Patient no.", prescription.PatientNo);
        }

        printer.Pair("Date", Readable(prescription.PrescribedAt));
        printer.Pair("Doctor", prescription.Doctor ?? "-");
        printer.Rule();

        if (prescription.Items.Count == 0)
        {
            // A SLIP WITH NO MEDICINES ON IT SAYS SO. Printing a header, a rule
            // and then nothing reads as a printer that ran out of paper, and a
            // patient sent to the pharmacy with it waits there for nothing.
            printer.Line("No medicines on this prescription.");
        }

        foreach (var item in prescription.Items)
        {
            printer.Bold(true).Line(item.MedicineName).Bold(false);
            printer.Line(string.Format(
                CultureInfo.InvariantCulture,
                "    {0}  {1}  for {2}   (qty {3})",
                Blank(item.Dose, "-"),
                Blank(item.Frequency, "-"),
                Blank(item.Duration, "-"),
                item.Quantity));
        }

        printer.Rule();
        Footer(printer, branchCode, printedAt, printedBy);
        printer.Feed();

        return Finish(printer, PrintService.Prescription, prescription.Id, copy);
    }

    /// <summary>
    /// A shift summary — expected cash against counted cash, and the difference.
    /// </summary>
    /// <remarks>
    /// <para>
    /// PRN-3, and 3.3's "expected cash against counted cash and the difference".
    /// Every figure is one the CLOUD worked out: this node has no till lifecycle
    /// and cannot open, close or reconcile a shift, so the summary is a reprint
    /// at the drawer rather than a reconciliation performed here.
    /// </para>
    /// <para>
    /// THE DIFFERENCE IS SIGNED AND NEVER ROUNDED AWAY. A surplus is as much a
    /// discrepancy as a shortfall, and a float that is quietly wrong every day
    /// stays quietly wrong until somebody prints this.
    /// </para>
    /// <para>
    /// AN OPEN SHIFT PRINTS WHAT IS EXPECTED AND STOPS. There is no counted
    /// figure until somebody has counted, and a zero in that line would read as
    /// an empty drawer.
    /// </para>
    /// </remarks>
    public static PrintableDocument ShiftSummary(
        HospitalSettings settings,
        ShiftDocument shift,
        int copy,
        string branchCode,
        string printedAt,
        string printedBy,
        int width = EscPos.Roll80Width)
    {
        ArgumentNullException.ThrowIfNull(shift);

        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Bold(true).Line("SHIFT SUMMARY").Bold(false).Align("left");

        Duplicate(printer, copy);

        printer.Feed();
        printer.Pair("Cashier", shift.Cashier ?? "-");
        printer.Pair("Shift", Sentence(shift.ShiftType));
        printer.Pair("Business date", shift.BusinessDate);
        printer.Pair("Opened", Readable(shift.OpenedAt));
        printer.Pair("Closed", Readable(shift.ClosedAt));
        printer.Rule();

        printer.Pair("Payments taken", shift.Payments.ToString(CultureInfo.InvariantCulture));
        printer.Pair("Cash received", Money(shift.Received));
        printer.Rule();

        printer.Pair("Opening float", Money(shift.OpeningFloat));

        if (shift.ExpectedCash is int expected)
        {
            printer.Bold(true).Pair("EXPECTED", Money(expected)).Bold(false);
        }

        if (shift.CountedCash is int counted)
        {
            printer.Pair("Counted", Money(counted));

            var difference = shift.Difference ?? (counted - (shift.ExpectedCash ?? 0));

            printer.Bold(true).Pair(
                difference == 0 ? "BALANCED" : difference > 0 ? "OVER BY" : "SHORT BY",
                Money(Math.Abs(difference))).Bold(false);
        }
        else
        {
            printer.Line("Not yet counted - this till is still open.");
        }

        printer.Rule();
        Footer(printer, branchCode, printedAt, printedBy);

        printer.Feed(2);
        printer.Line("Cashier signature: ..............................");
        printer.Feed();
        printer.Line("Checked by: .....................................");

        return Finish(printer, PrintService.ShiftSummary, shift.Id, copy);
    }

    /// <summary>The priced lines of a bill, or a word saying there are none.</summary>
    private static void Lines(EscPos printer, BillDocument bill)
    {
        if (bill.Items.Count == 0)
        {
            // A BILL WITH NO LINES IS A REAL STATE, not a fault: a visit opened
            // and nothing charged yet. Saying so is what stops a cashier
            // hunting for a printer fault that is not there.
            printer.Line("No charges on this bill.");

            return;
        }

        foreach (var item in bill.Items)
        {
            printer.Item(item.Description, item.Quantity, Money(item.LineTotal));
        }
    }

    /// <summary>
    /// Minor units as money reads on paper.
    /// </summary>
    /// <remarks>
    /// THE CLOUD'S <c>Money::format()</c>, CHARACTER FOR CHARACTER: "UGX" and
    /// then the whole number with thousands separated by commas and no decimal
    /// part at all. A branch receipt that formatted its own way would be
    /// noticeably not the hospital's receipt, and the amounts on the two would
    /// have to be compared digit by digit rather than read.
    ///
    /// INVARIANT CULTURE, DELIBERATELY. The machine's locale decides where a
    /// comma goes otherwise, so one reception desk would print 50,000 and
    /// another 50.000 for the same money.
    /// </remarks>
    private static string Money(int minor) =>
        "UGX " + minor.ToString("#,##0", CultureInfo.InvariantCulture);

    /// <summary>
    /// A page that proves a printer works.
    /// </summary>
    /// <remarks>
    /// <para>
    /// IT PRINTS THE SETTINGS IT WAS SENT WITH, which is the whole point. Half
    /// of all printer problems in a branch are a right printer reached at a
    /// wrong address or a roll laid out at the wrong width, and both are
    /// invisible on a page that only says "test". This one says which printer
    /// the node thinks it is, over what transport, at what width — so the page
    /// in somebody's hand either matches the screen or names the mistake.
    /// </para>
    /// <para>
    /// THE RULER LINE IS NOT DECORATION. It is exactly as wide as the paper is
    /// configured to be, so a roll set up as 80mm but actually 58mm wraps it
    /// visibly — the one fault that otherwise shows up months later as receipts
    /// that are mysteriously too long.
    /// </para>
    /// </remarks>
    public static PrintableDocument TestPage(
        HospitalSettings settings,
        PrinterTarget target,
        string printedAt,
        string printedBy)
    {
        ArgumentNullException.ThrowIfNull(target);

        var width = target.Columns;
        var printer = EscPos.Begin(width);

        Header(printer, settings);

        printer.Align("center").Line("PRINTER TEST").Align("left");
        printer.Feed();

        var model = PrinterModel.Of(target.Model);

        printer.Pair("Printer", target.Name);
        printer.Pair("For", target.Role);
        printer.Pair("Make", model.Label);
        printer.Pair("Transport", target.Transport);
        printer.Pair("Address", target.Address);
        printer.Pair("Paper", target.Paper);
        printer.Pair("Width", width.ToString(CultureInfo.InvariantCulture) + " characters");
        printer.Pair("Printed", printedAt);

        if (printedBy.Length > 0)
        {
            printer.Pair("By", printedBy);
        }

        printer.Rule();
        printer.Line("The line below is exactly as wide as this paper is set to be.");
        printer.Line("If it wraps onto two lines, the width is wrong.");
        printer.Line(Ruler(width));
        printer.Rule();

        // WHAT THE PAPER SHOULD DO NEXT, SAID ON THE PAPER. The cut and the
        // drawer are the two settings nobody can check by looking at a screen:
        // a printer that is not cutting looks exactly like a printer that was
        // told not to. Printing the expectation turns the test page into the
        // answer — if it says the paper will be cut and it was not, the make is
        // wrong, and the list offers the one that sends the older command.
        if (PaperKind.IsRoll(target.Paper))
        {
            printer.Pair(
                "After this page",
                target.CutPaper && model.Cut != CutCommand.None
                    ? "the paper is cut"
                    : "the paper feeds out to be torn off");

            if (target.OpenDrawer)
            {
                printer.Pair("Cash drawer", model.HasDrawer ? "should open now" : "no socket on this make");
            }

            printer.Rule();
        }

        printer.Align("center").Line("If you can read this, the printer works.").Align("left");

        return Finish(printer, "printer_test", target.Id, 1);
    }

    /// <summary>The hospital, on everything it prints.</summary>
    private static void Header(EscPos printer, HospitalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        printer.Align("center").Big(true).Bold(true);
        printer.Line(settings.Name);
        printer.Big(false).Bold(false);

        if (settings.Address.Length > 0)
        {
            printer.Line(settings.Address);
        }

        if (settings.Phone.Length > 0)
        {
            printer.Line(settings.Phone);
        }

        printer.Align("left").Rule('=');
    }

    /// <summary>
    /// PRN-4's banner.
    /// </summary>
    /// <remarks>
    /// BIG, CENTRED, AND ABOVE THE DOCUMENT'S OWN NUMBER. The whole purpose is
    /// that nobody mistakes a reprint for a first copy, so it goes where the eye
    /// lands before it finds anything worth mistaking.
    /// </remarks>
    private static void Duplicate(EscPos printer, int copy)
    {
        if (copy <= 1)
        {
            return;
        }

        printer.Feed();
        printer.Align("center").Big(true).Line("DUPLICATE").Big(false);
        printer.Line(string.Create(CultureInfo.InvariantCulture, $"Copy {copy}"));
        printer.Align("left");
    }

    private static void Footer(EscPos printer, string branchCode, string printedAt, string printedBy)
    {
        printer.Pair("Branch", branchCode);
        printer.Pair("Printed", Readable(printedAt));

        if (!string.IsNullOrWhiteSpace(printedBy))
        {
            printer.Pair("By", printedBy);
        }
    }

    private static PrintableDocument Finish(EscPos printer, string document, string id, int copy) =>
        PrintableDocument.From(printer, document, id, copy);

    /// <summary>A rule marked every ten characters, for counting.</summary>
    private static string Ruler(int width)
    {
        var ruler = new System.Text.StringBuilder(width);

        for (var column = 1; column <= width; column++)
        {
            ruler.Append(column % 10 == 0 ? (char)('0' + (column / 10 % 10)) : '.');
        }

        return ruler.ToString();
    }

    /// <summary>Age as a person would say it, from whichever field is filled.</summary>
    private static string Age(PatientDto patient)
    {
        if (patient.AgeYears is int years and >= 0)
        {
            return years == 1 ? "1 year" : years.ToString(CultureInfo.InvariantCulture) + " years";
        }

        return string.IsNullOrWhiteSpace(patient.Dob) ? "" : Readable(patient.Dob);
    }

    /// <summary>UI-6: dates read DD/MM/YYYY.</summary>
    private static string Readable(string? timestamp)
    {
        if (string.IsNullOrWhiteSpace(timestamp))
        {
            return "-";
        }

        return DateTimeOffset.TryParse(
            timestamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed.ToString(
                timestamp.Length <= 10 ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm",
                CultureInfo.InvariantCulture)
            : timestamp;
    }

    private static string Blank(string? preferred, string? fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? (fallback ?? "") : preferred;

    private static string Sentence(string? value)
    {
        var text = (value ?? "").Replace('_', ' ').Trim();

        return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
