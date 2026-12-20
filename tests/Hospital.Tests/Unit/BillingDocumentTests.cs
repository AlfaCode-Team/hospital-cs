using System;
using System.Linq;
using System.Threading.Tasks;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Tests.Unit;

/// <summary>
/// The four documents a cashier's screen issues: receipt, invoice,
/// prescription, shift summary.
/// </summary>
/// <remarks>
/// <para>
/// ITEM 1 OF THE 20 DECEMBER CHANGE REQUESTS. "No Print button is visible on
/// bills, receipts or invoices." On this node the button had nothing to call:
/// <c>DocumentBuilder</c> laid out a patient card, a visit slip and a test page
/// and nothing a till ever hands over.
/// </para>
/// <para>
/// EVERY ASSERTION IS ON THE PAPER. These documents are rendered HERE — the
/// node owns the printer, which is the reason it exists in this form — so what
/// a test can usefully check is the text that comes out, not a DTO the browser
/// would have laid out.
/// </para>
/// </remarks>
public static class BillingDocumentTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("printing", "a receipt says what was paid, and what is still owed", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var print = Service(fixture);

            await BillAsync(fixture, total: 50000, paid: 30000, balance: 20000).ConfigureAwait(false);
            await PaymentAsync(fixture, amount: 30000, tendered: 50000, change: 20000).ConfigureAwait(false);

            var receipt = await print.ReceiptAsync("pay-1", Cashier).ConfigureAwait(false);
            var paper = Paper(receipt);

            Assert.Equal("receipt", receipt.Document);
            Assert.Equal("pay-1", receipt.DocumentId);
            Assert.False(receipt.IsDuplicate, "the first receipt was labelled a duplicate.");

            Assert.True(paper.Contains("RCT-0001", StringComparison.Ordinal), "no receipt number on the receipt.");
            Assert.True(paper.Contains("DM-B000004", StringComparison.Ordinal), "no bill number on the receipt.");
            Assert.True(paper.Contains("Amina Nakato", StringComparison.Ordinal), "no patient on the receipt.");

            // ── THE MONEY, IN THE CLOUD'S OWN FORMAT ───────────────────────
            //
            // "UGX 50,000" character for character, because a branch receipt
            // that formatted its own way would have to be compared with the
            // cloud's digit by digit rather than read.
            Assert.True(paper.Contains("UGX 50,000", StringComparison.Ordinal), "no total on the receipt.");
            Assert.True(paper.Contains("UGX 30,000", StringComparison.Ordinal), "no amount paid on the receipt.");

            // ── AND THE BALANCE, WHICH IS WHY ITEM 2 AND ITEM 1 ARRIVE
            //    TOGETHER ────────────────────────────────────────────────────
            //
            // A part payment is what a branch takes all day now. A receipt that
            // omitted the balance when there was one would be the patient's
            // only record of a debt they still owe.
            Assert.True(paper.Contains("BALANCE", StringComparison.Ordinal), "no balance line on the receipt.");
            Assert.True(paper.Contains("UGX 20,000", StringComparison.Ordinal), "the balance is not on the receipt.");

            // THE LINES OF THE BILL ARE ON IT TOO, or a patient cannot tell
            // what they have just paid for.
            Assert.True(paper.Contains("Consultation", StringComparison.Ordinal), "no charges on the receipt.");

            // ── PRN-4 ──────────────────────────────────────────────────────
            var again = await print.ReceiptAsync("pay-1", Cashier).ConfigureAwait(false);

            Assert.True(again.IsDuplicate, "a reprinted receipt was not marked a duplicate.");
            Assert.Equal(2, again.Copy);
            Assert.True(
                Paper(again).Contains("DUPLICATE", StringComparison.Ordinal),
                "a reprinted receipt does not say DUPLICATE on the paper.");
        });

        tests.Add("printing", "an invoice is never a receipt, and says so", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var print = Service(fixture);

            await BillAsync(fixture, total: 50000, paid: 0, balance: 50000).ConfigureAwait(false);

            var invoice = await print.InvoiceAsync("bill-1", Cashier).ConfigureAwait(false);
            var paper = Paper(invoice);

            Assert.Equal("invoice", invoice.Document);
            Assert.True(paper.Contains("INVOICE", StringComparison.Ordinal), "the invoice is not titled.");
            Assert.True(paper.Contains("DUE", StringComparison.Ordinal), "an invoice must say what is DUE.");

            // THE DISTINCTION IS THE DOCUMENT'S WHOLE PURPOSE. A paper that
            // looked like a receipt and recorded no payment would be a patient
            // holding proof of a payment they never made.
            Assert.True(
                paper.Contains("This is not a receipt.", StringComparison.Ordinal),
                "the invoice does not disclaim being a receipt.");

            Assert.True(
                !paper.Contains("RECEIPT", StringComparison.Ordinal),
                "the invoice calls itself a receipt.");

            // ── AND ITS COPY COUNT IS ITS OWN ──────────────────────────────
            //
            // An invoice and a receipt for the same visit are two different
            // claims. Counting them together would stamp the first receipt
            // DUPLICATE because an invoice had been printed.
            await PaymentAsync(fixture, amount: 50000, tendered: null, change: null).ConfigureAwait(false);

            var receipt = await print.ReceiptAsync("pay-1", Cashier).ConfigureAwait(false);

            Assert.False(receipt.IsDuplicate,
                "printing an invoice made the first receipt come out as a duplicate.");
        });

        tests.Add("printing", "a prescription names each medicine, its dose and how long for", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var print = Service(fixture);

            await PatientAsync(fixture).ConfigureAwait(false);
            await fixture.SeedAsync(
                "hms_users", "doc-1", 1, Ts,
                ("username", "okello"), ("full_name", "Dr Okello"), ("password_hash", "not-a-hash"))
                .ConfigureAwait(false);

            await fixture.SeedAsync(
                "hms_prescriptions", "rx-1", 1, Ts,
                ("visit_id", "visit-1"), ("patient_id", "pat-1"),
                ("prescribed_by", "doc-1"), ("prescribed_at", Ts), ("status", "pending"))
                .ConfigureAwait(false);

            await fixture.SeedAsync(
                "hms_prescription_items", "rxi-1", 1, Ts,
                ("prescription_id", "rx-1"), ("medicine_id", "med-1"),
                ("medicine_name", "Coartem 20/120"), ("quantity", 24),
                ("dose", "4 tablets"), ("frequency", "twice a day"), ("duration", "3 days"),
                ("line_no", 1))
                .ConfigureAwait(false);

            // A SECOND LINE WITH HOLES IN IT. Dose, frequency and duration are
            // all nullable, and a slip that printed "  for " with nothing round
            // it is the layout a pharmacist cannot read.
            await fixture.SeedAsync(
                "hms_prescription_items", "rxi-2", 1, Ts,
                ("prescription_id", "rx-1"), ("medicine_id", "med-2"),
                ("medicine_name", "Paracetamol 500mg"), ("quantity", 12),
                ("dose", null), ("frequency", null), ("duration", null), ("line_no", 2))
                .ConfigureAwait(false);

            var slip = await print.PrescriptionAsync("rx-1", Pharmacist).ConfigureAwait(false);
            var paper = Paper(slip);

            Assert.Equal("prescription", slip.Document);
            Assert.True(paper.Contains("PRESCRIPTION", StringComparison.Ordinal), "the slip is not titled.");
            Assert.True(paper.Contains("Amina Nakato", StringComparison.Ordinal), "no patient on the slip.");
            Assert.True(paper.Contains("Dr Okello", StringComparison.Ordinal), "no doctor on the slip.");

            Assert.True(paper.Contains("Coartem 20/120", StringComparison.Ordinal), "a medicine is missing.");
            Assert.True(paper.Contains("4 tablets", StringComparison.Ordinal), "a dose is missing.");
            Assert.True(paper.Contains("twice a day", StringComparison.Ordinal), "a frequency is missing.");
            Assert.True(paper.Contains("(qty 24)", StringComparison.Ordinal), "a quantity is missing.");

            Assert.True(paper.Contains("Paracetamol 500mg", StringComparison.Ordinal), "the second medicine is missing.");
            Assert.True(paper.Contains("-  -  for -", StringComparison.Ordinal),
                "a medicine with no dose recorded prints a blank where the dose should be.");

            // ── THE MEDICINE'S NAME IS ALONE ON ITS LINE ───────────────────
            //
            // A pharmacist reads down a column of names. A name buried mid-line
            // between a dose and a duration is the layout that produces the
            // wrong box.
            Assert.True(
                slip.Lines.Any(line => string.Equals(line.Trim(), "Coartem 20/120", StringComparison.Ordinal)),
                "the medicine's name is not on a line of its own.");
        });

        tests.Add("printing", "a shift summary reprints what the cloud reconciled, and says when it has not", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var print = Service(fixture);

            await fixture.SeedAsync(
                "hms_users", "cash-1", 1, Ts,
                ("username", "nakato"), ("full_name", "Grace Nakato"), ("password_hash", "not-a-hash"))
                .ConfigureAwait(false);

            // ── A SHIFT STILL OPEN: NOTHING COUNTED YET ────────────────────
            await fixture.SeedAsync(
                "hms_shifts", "shift-open", 1, Ts,
                ("user_id", "cash-1"), ("shift_type", "day"), ("business_date", "2026-12-20"),
                ("opened_at", Ts), ("closed_at", null), ("opening_float", 100000),
                ("counted_cash", null), ("expected_cash", null), ("difference", null))
                .ConfigureAwait(false);

            var open = Paper(await print.ShiftSummaryAsync("shift-open", Cashier).ConfigureAwait(false));

            Assert.True(open.Contains("SHIFT SUMMARY", StringComparison.Ordinal), "the summary is not titled.");
            Assert.True(open.Contains("Grace Nakato", StringComparison.Ordinal), "no cashier on the summary.");
            Assert.True(open.Contains("UGX 100,000", StringComparison.Ordinal), "no opening float on the summary.");

            // A ZERO IN THE COUNTED LINE WOULD READ AS AN EMPTY DRAWER.
            Assert.True(
                open.Contains("still open", StringComparison.Ordinal),
                "an uncounted till does not say it has not been counted.");
            Assert.True(
                !open.Contains("BALANCED", StringComparison.Ordinal)
                && !open.Contains("SHORT BY", StringComparison.Ordinal),
                "an uncounted till reported a difference.");

            // ── A SHIFT THE CLOUD CLOSED SHORT ─────────────────────────────
            //
            // The difference is SIGNED and never rounded away: a surplus is as
            // much a discrepancy as a shortfall.
            await fixture.SeedAsync(
                "hms_shifts", "shift-closed", 1, Ts,
                ("user_id", "cash-1"), ("shift_type", "night"), ("business_date", "2026-12-19"),
                ("opened_at", Ts), ("closed_at", Ts), ("opening_float", 100000),
                ("counted_cash", 148000), ("expected_cash", 150000), ("difference", -2000))
                .ConfigureAwait(false);

            var closed = Paper(await print.ShiftSummaryAsync("shift-closed", Cashier).ConfigureAwait(false));

            Assert.True(closed.Contains("EXPECTED", StringComparison.Ordinal), "no expected cash on the summary.");
            Assert.True(closed.Contains("UGX 150,000", StringComparison.Ordinal), "the expected figure is wrong.");
            Assert.True(closed.Contains("UGX 148,000", StringComparison.Ordinal), "the counted figure is wrong.");
            Assert.True(closed.Contains("SHORT BY", StringComparison.Ordinal),
                "a till 2,000 down did not report a shortfall.");
            Assert.True(closed.Contains("UGX 2,000", StringComparison.Ordinal),
                "the shortfall is not on the paper.");

            // AND IT IS SIGNED FOR BY TWO PEOPLE.
            Assert.True(closed.Contains("Cashier signature", StringComparison.Ordinal), "nowhere to sign.");
            Assert.True(closed.Contains("Checked by", StringComparison.Ordinal), "nowhere to countersign.");
        });

        tests.Add("printing", "the four new documents are gated where the cloud gates them", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var print = Service(fixture);

            await BillAsync(fixture, total: 1000, paid: 0, balance: 1000).ConfigureAwait(false);

            // A TRIAGE NURSE HOLDS NOTHING ON `billing`. The cloud gates
            // GET /bills/{id}/invoice on billing,view and this is the same
            // gate — a document is a read of a record, and a role that cannot
            // read the record must not be able to print it either.
            var refused = false;

            try
            {
                await print.InvoiceAsync("bill-1", Triage).ConfigureAwait(false);
            }
            catch (Exception)
            {
                refused = true;
            }

            Assert.True(refused, "a triage nurse printed an invoice. Printing is a read, and this is not her record.");

            // AND THE REFUSAL LEFT NO LOG ROW, so the cashier's first invoice
            // is still an ORIGINAL. A refused print that had already counted
            // itself would stamp the next one DUPLICATE.
            var first = await print.InvoiceAsync("bill-1", Cashier).ConfigureAwait(false);

            Assert.False(first.IsDuplicate,
                "a refused print counted itself, so the first real one came out as a copy.");
        });
    }

    private const string Ts = "2026-01-02 03:04:05";

    private static readonly Caller Cashier = new()
    {
        UserId = "cash-1",
        Username = "nakato",
        Roles = ["cashier"],
    };

    private static readonly Caller Pharmacist = new()
    {
        UserId = "pharm-1",
        Username = "opio",
        Roles = ["pharmacy"],
    };

    private static readonly Caller Triage = new()
    {
        UserId = "triage-1",
        Username = "akello",
        Roles = ["triage"],
    };

    private static string Paper(PrintedDocumentDto document) => string.Join("\n", document.Lines);

    private static async Task PatientAsync(Fixture fixture) =>
        await fixture.SeedAsync(
            "hms_patients", "pat-1", 1, Ts,
            ("patient_no", "P-0001"), ("full_name", "Amina Nakato"), ("phone", "0700000001"))
            .ConfigureAwait(false);

    private static async Task BillAsync(Fixture fixture, int total, int paid, int balance)
    {
        await PatientAsync(fixture).ConfigureAwait(false);

        await fixture.SeedAsync(
            "hms_visits", "visit-1", 1, Ts,
            ("visit_no", "V-0001"), ("patient_id", "pat-1"), ("type", "opd"), ("status", "open"))
            .ConfigureAwait(false);

        await fixture.SeedAsync(
            "hms_bills", "bill-1", 1, Ts,
            ("bill_no", "DM-B000004"), ("visit_id", "visit-1"), ("patient_id", "pat-1"),
            ("patient_name", "Amina Nakato"),
            ("total", total), ("paid", paid), ("balance", balance), ("status", "open"))
            .ConfigureAwait(false);

        await fixture.SeedAsync(
            "hms_bill_items", "line-1", 1, Ts,
            ("bill_id", "bill-1"), ("item_type", "service"), ("description", "Consultation"),
            ("quantity", 1), ("unit_price", total), ("line_total", total), ("line_no", 1))
            .ConfigureAwait(false);
    }

    private static async Task PaymentAsync(Fixture fixture, int amount, int? tendered, int? change) =>
        await fixture.SeedAsync(
            "hms_payments", "pay-1", 1, Ts,
            ("receipt_no", "RCT-0001"), ("bill_id", "bill-1"), ("amount", amount),
            ("method", "cash"), ("tendered", tendered), ("change_given", change),
            ("received_by", "cash-1"), ("paid_at", Ts))
            .ConfigureAwait(false);

    private static PrintService Service(Fixture fixture) =>
        new(
            new PatientRepository(fixture.Database),
            new VisitRepository(fixture.Database),
            new PrintLogRepository(fixture.Database),
            new DocumentRepository(fixture.Database),
            new SettingsRepository(fixture.Database),
            new PrinterRegistry(fixture.Database, fixture.Clock),
            new PrintQueue(fixture.Database, fixture.Clock),
            new FakePrinter(),
            fixture.Work,
            fixture.Audit,
            fixture.Permits,
            "TST",
            fixture.BranchId);
}
