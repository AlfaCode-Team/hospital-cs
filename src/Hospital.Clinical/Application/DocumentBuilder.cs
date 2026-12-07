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

        printer.Pair("Printer", target.Name);
        printer.Pair("For", target.Role);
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
