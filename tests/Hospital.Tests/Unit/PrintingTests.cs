using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Infrastructure.Controllers;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Tests.Unit;

/// <summary>
/// The printing stack: layout, delivery, and what happens when the printer is off.
/// </summary>
/// <remarks>
/// <para>
/// PRN-1 (ESC/POS, 80mm, no dialog), PRN-5 (offline: retry or save as PDF, never
/// lose the sale) and PRN-6 (per-PC default printer) — the last two of which are
/// unimplemented on the cloud and could not be otherwise, because a browser
/// cannot open a socket.
/// </para>
/// <para>
/// THE TEST THAT MATTERS MOST IS "an abandoned document releases its copy
/// number". Everything else here is layout, and a layout fault is visible on the
/// first page somebody prints. That one is invisible: it only shows up as a
/// patient holding a receipt stamped DUPLICATE for a payment they made once, in
/// a branch whose printer was switched off, weeks after anybody would connect
/// the two.
/// </para>
/// </remarks>
public static class PrintingTests
{
    public static void Register(TestRegistry tests)
    {
        // ── Layout ────────────────────────────────────────────────────────────

        tests.Add("printing", "the roll is the cloud's 48 columns, read from its source", () =>
        {
            // PINNED AGAINST THE PHP FILE ITSELF, not against a number repeated
            // here. Two layout engines render the same receipts for the same
            // printers; if the cloud's width ever moves, a receipt issued
            // offline and the same receipt reprinted online would differ, and
            // nothing else in either codebase would notice.
            var php = PhpSource("Infrastructure/Printing/EscPos.php");

            if (php is null)
            {
                // The PHP plugin is a separate repository and may not be
                // checked out beside this one. Skipping beats a red suite that
                // means nothing about this code.
                return Task.CompletedTask;
            }

            var declared = Regex.Match(php, @"const\s+int\s+WIDTH\s*=\s*(\d+)");

            Assert.True(declared.Success, "Could not find EscPos::WIDTH in the cloud's source.");

            Assert.Equal(
                int.Parse(declared.Groups[1].Value, CultureInfo.InvariantCulture),
                EscPos.Roll80Width,
                "This node lays a receipt out at a different width from the cloud.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "a pair puts the value hard against the right margin", () =>
        {
            var printer = EscPos.Begin(24);

            printer.Pair("TOTAL", "UGX 12,000");

            var line = printer.Lines()[^1];

            Assert.Equal(24, line.Length, "A pair did not fill the paper's width exactly.");
            Assert.True(line.EndsWith("UGX 12,000", StringComparison.Ordinal));
            Assert.True(line.StartsWith("TOTAL", StringComparison.Ordinal));

            // THE VALUE WINS WHEN THEY DO NOT FIT. A truncated description is
            // still recognisable; a truncated figure is a different number.
            var tight = EscPos.Begin(16);

            tight.Pair("A very long description indeed", "UGX 1,000,000");

            Assert.True(
                tight.Lines()[^1].EndsWith("UGX 1,000,000", StringComparison.Ordinal),
                "The amount was truncated to make room for the description.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "a name that is not ASCII is folded, not mangled", () =>
        {
            var printer = EscPos.Begin();

            printer.Line("Béatrice Ngozi");

            var bytes = Encoding.ASCII.GetString(printer.Bytes());

            Assert.True(
                bytes.Contains("Beatrice Ngozi", StringComparison.Ordinal),
                "An accented name did not reach the printer as legible ASCII.");

            // AND THE PREVIEW KEEPS THE REAL SPELLING. The fold is for the
            // device, which has no code page we can know; a screen has no such
            // problem and showing a clerk "Beatrice" would make them think the
            // record was wrong.
            Assert.True(printer.Text().Contains("Béatrice", StringComparison.Ordinal));

            return Task.CompletedTask;
        });

        tests.Add("printing", "a document is laid out for the paper the printer holds", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var card = DocumentBuilder.Card(
                HospitalSettings.Empty,
                new PatientDto { Id = "p1", PatientNo = "TST-000001", FullName = "Narrow Roll" },
                copy: 1,
                "TST",
                "2026-12-06 08:00:00",
                "nakato",
                PaperKind.Columns(PaperKind.Roll58));

            Assert.Equal(EscPos.Roll58Width, card.Width);

            foreach (var line in card.Lines)
            {
                Assert.True(
                    line.Length <= EscPos.Roll58Width,
                    $"A line is {line.Length} characters on a {EscPos.Roll58Width}-column roll: {line}");
            }
        });

        tests.Add("printing", "a reprint carries DUPLICATE in the bytes the printer gets", () =>
        {
            var card = DocumentBuilder.Card(
                HospitalSettings.Empty,
                new PatientDto { Id = "p1", PatientNo = "TST-000001", FullName = "Second Copy" },
                copy: 2,
                "TST",
                "2026-12-06 08:00:00",
                "nakato",
                EscPos.Roll80Width);

            Assert.True(card.IsDuplicate);

            // IN THE BYTES, NOT ONLY IN THE PREVIEW. PRN-4's banner has to be on
            // the PAPER; a flag that only the screen honours is no protection at
            // all, because the screen is not what gets handed over.
            Assert.True(
                Encoding.ASCII.GetString(card.EscPosBytes).Contains("DUPLICATE", StringComparison.Ordinal),
                "A reprint's ESC/POS stream has no DUPLICATE banner.");

            Assert.True(
                Encoding.ASCII.GetString(card.EscPosBytes).Contains("Copy 2", StringComparison.Ordinal));

            return Task.CompletedTask;
        });

        tests.Add("printing", "the hospital's name comes off the synced settings row", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            // hms_settings ARRIVES DOWN THE SYNC and nothing in this node read
            // it until printing needed to. A receipt with no hospital on it is
            // not a receipt.
            await fixture.SeedAsync(
                "hms_settings",
                "s-name",
                1,
                "2026-12-06 08:00:00",
                ("setting_key", HospitalSettings.HospitalName),
                ("setting_value", "Red Sea Specialized Medical Service")).ConfigureAwait(false);

            await fixture.SeedAsync(
                "hms_settings",
                "s-phone",
                1,
                "2026-12-06 08:00:00",
                ("setting_key", HospitalSettings.HospitalPhone),
                ("setting_value", "+256 700 000 000")).ConfigureAwait(false);

            var settings = await new SettingsRepository(fixture.Database)
                .LoadAsync(fixture.BranchId)
                .ConfigureAwait(false);

            Assert.Equal("Red Sea Specialized Medical Service", settings.Name);
            Assert.Equal("+256 700 000 000", settings.Phone);

            // AN ABSENT SETTING IS A SENTENCE, NOT A BLANK. An empty heading
            // reads as a rendering fault and gets reported as one; this names
            // the screen that fixes it.
            Assert.Equal("Hospital name not set", HospitalSettings.Empty.Name);
        });

        // ── Which bytes go to which printer ───────────────────────────────────

        tests.Add("printing", "a roll gets ESC/POS and big paper never does", () =>
        {
            var document = DocumentBuilder.Card(
                HospitalSettings.Empty,
                new PatientDto { Id = "p1", PatientNo = "TST-1", FullName = "Any Body" },
                1,
                "TST",
                "2026-12-06 08:00:00",
                "nakato");

            var roll = document.PayloadFor(Target(PrinterTransport.Tcp, PaperKind.Roll80));

            Assert.Equal(PrintPayload.EscPosKind, roll.Kind);

            // A WINDOWS QUEUE GETS TEXT, which the spooler's own print processor
            // renders through whatever driver the printer has. That one line is
            // what makes A4 work on Windows with no PDF dependency at all.
            var windows = document.PayloadFor(Target(PrinterTransport.Windows, PaperKind.A4));

            Assert.Equal(PrintPayload.TextKind, windows.Kind);

            // CUPS AND A FOLDER GET THE PDF — one renders it, the other is a
            // file somebody opens. PRN-5's "save as PDF".
            Assert.Equal(
                PrintPayload.PdfKind,
                document.PayloadFor(Target(PrinterTransport.Cups, PaperKind.A4)).Kind);

            Assert.Equal(
                PrintPayload.PdfKind,
                document.PayloadFor(Target(PrinterTransport.Folder, PaperKind.A5)).Kind);

            return Task.CompletedTask;
        });

        // ── The make of printer, and what it is told to do with the paper ────
        //
        // THE BRANCH ASKED FOR THE XPRINTER BY NAME. It speaks ESC/POS, so the
        // bytes were never the difficulty — the difficulty was that setting one
        // up meant knowing that `roll80` is the 80mm roll, and that two of the
        // settings on the form did nothing at all.

        tests.Add("printing", "an Xprinter cuts an 80mm roll and feeds out a 58mm one", () =>
        {
            var document = Anything();

            // THE 80mm MODELS CARRY A CUTTER. GS V 66 0 is the cut: feed to the
            // blade, partial cut. The four line feeds before it are the node's,
            // because the blade sits above the print head and cutting on the
            // spot slices through the last lines of the receipt.
            var eighty = document.PayloadFor(Roll(PrinterModel.Xprinter80));

            Assert.True(
                Carries(eighty.Bytes, [0x1D, (byte)'V', 66, 0]),
                "An Xprinter 80mm was not told to cut the paper.");

            // THE 58mm DESK MODELS HAVE NO CUTTER AT ALL, so there is no cut
            // command in the stream — the paper feeds out to be torn off. A
            // command it would merely ignore is not the point: the settings
            // screen reads this same fact and stops offering a tick box the
            // printer cannot obey.
            var fiftyEight = document.PayloadFor(Roll(PrinterModel.Xprinter58));

            Assert.True(
                !Carries(fiftyEight.Bytes, [0x1D, (byte)'V']),
                "An Xprinter 58mm has no cutter, but a cut command was sent to it.");

            Assert.Equal(
                32,
                PaperKind.Columns(PrinterModel.Of(PrinterModel.Xprinter58).Paper),
                "A 58mm roll is 32 characters wide; at 48 every line of every receipt wraps.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "the cash drawer opens, which it never did before", () =>
        {
            // THIS IS THE DEFECT THIS WORK FOUND. "Open the cash drawer" was
            // stored on the printer, shown on its row and offered in its form,
            // and EscPos.OpenDrawer was called from nowhere in the entire
            // codebase. A till whose drawer is wired to the printer — which is
            // how they are wired — simply never opened, and that does not look
            // like a setting that is broken. It looks like a drawer that was
            // never connected.
            var document = Anything();

            var opens = document.PayloadFor(Roll(PrinterModel.Xprinter80, drawer: true));

            Assert.True(
                Carries(opens.Bytes, [0x1B, (byte)'p', 0, 25, 250]),
                "The printer was not told to open the cash drawer.");

            var shut = document.PayloadFor(Roll(PrinterModel.Xprinter80, drawer: false));

            Assert.True(
                !Carries(shut.Bytes, [0x1B, (byte)'p']),
                "A printer with the drawer switched off was still told to open it.");

            // THE KICK COMES BEFORE THE CUT. The printer runs the stream in
            // order, so the drawer is open while the last lines are still
            // printing and the cashier is already reaching for change.
            var kick = IndexOf(opens.Bytes, [0x1B, (byte)'p']);
            var cut = IndexOf(opens.Bytes, [0x1D, (byte)'V']);

            Assert.True(kick >= 0 && cut > kick, "The drawer opens after the paper is cut.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "a printer told not to cut the paper does not cut it", () =>
        {
            // THE OTHER HALF OF THE SAME DEFECT. The document builder cut every
            // roll unconditionally, so this tick box decided nothing either.
            var document = Anything();

            var payload = document.PayloadFor(Roll(PrinterModel.Xprinter80, cut: false));

            Assert.True(
                !Carries(payload.Bytes, [0x1D, (byte)'V']),
                "A printer set not to cut the paper was sent a cut command.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "a printer set up before the make was asked for prints as it always did", () =>
        {
            // THE ONE TEST HERE THAT IS ABOUT NOT CHANGING ANYTHING. Every
            // printer in every clinic was set up without a make, and the column
            // defaults for them; if that default cut differently, or laid a
            // receipt out at another width, this release would arrive as a roll
            // of wasted paper on a Monday morning.
            var document = Anything();

            var inherited = new PrinterTarget
            {
                Name = "Front desk thermal",
                Transport = PrinterTransport.Tcp,
                Address = "10.0.0.31:9100",
                Paper = PaperKind.Roll80,
            };

            Assert.Equal(PrinterModel.EscPos80, PrinterModel.Of(inherited.Model).Id);
            Assert.Equal(48, inherited.Columns);

            Assert.True(
                Carries(document.PayloadFor(inherited).Bytes, [0x1D, (byte)'V', 66, 0]),
                "A printer with no make recorded stopped cutting the way it used to.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "the make whose cutter ignores the usual command sends the older one", () =>
        {
            // GS V 1 IS EPSON'S FUNCTION A — a partial cut where the paper
            // stands, with no feed of its own. The node has already fed four
            // lines by then, so the cut still lands below the last line.
            var payload = Anything().PayloadFor(Roll(PrinterModel.EscPosPlainCut));

            Assert.True(
                Carries(payload.Bytes, [0x1D, (byte)'V', 1]),
                "The older cut command was not sent.");

            Assert.True(
                !Carries(payload.Bytes, [0x1D, (byte)'V', 66]),
                "Both cut commands were sent, so the paper is cut twice.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "the cut and the drawer are not part of the document", () =>
        {
            // WHICH IS WHY THEY MOVED OUT OF THE BUILDER. The same rendered
            // receipt is previewed on a screen, written to a PDF, reprinted onto
            // A5 and queued for retry; only the roll wants control codes on the
            // end of it, and a reader opening the PDF must not find them.
            var document = Anything();

            Assert.True(
                document.Text.IndexOf('\x1D') < 0 && document.Text.IndexOf('\x1B') < 0,
                "A control code reached the document's plain text.");

            var cutter = document.PayloadFor(Roll(PrinterModel.Xprinter80));
            var tearer = document.PayloadFor(Roll(PrinterModel.Xprinter58));

            // THE WORDS ARE IDENTICAL AND ONLY THE TRAILER DIFFERS, so a receipt
            // handed over at a till with a cutter and the same receipt torn off
            // at the desk next to it say the same thing.
            Assert.Equal(
                Encoding.ASCII.GetString(tearer.Bytes).TrimEnd('\n'),
                Encoding.ASCII.GetString(cutter.Bytes)[..IndexOf(cutter.Bytes, [0x1D, (byte)'V'])]
                    .TrimEnd('\n'),
                "The two printers were sent different documents, not the same document.");

            return Task.CompletedTask;
        });

        tests.Add("printing", "the console is offered every make this build knows", async () =>
        {
            // THE DROPDOWN IS SERVED, NOT WRITTEN INTO THE BROWSER. The console
            // has no copy of the makes: if this endpoint stopped sending them
            // the Make field would be an empty select and nothing else would
            // fail, so a printer could be saved with no make at all. The
            // service is not touched by this action — the vocabulary is what
            // this build understands, and the screen asking is already behind an
            // admin gate.
            var options = await new PrinterController(null!)
                .Options(null, System.Threading.CancellationToken.None)
                .ConfigureAwait(false);

            Assert.True(options.IsSuccess, "The console cannot read the printer options at all.");

            var payload = options.Payload;

            Assert.True(payload is not null, "The options endpoint answered with nothing.");

            var models = payload!.GetType().GetProperty("models")?.GetValue(payload)
                as System.Collections.IEnumerable;

            Assert.True(models is not null, "The options no longer carry the printer makes.");

            var offered = new List<string>();

            foreach (var model in models!)
            {
                var id = model.GetType().GetProperty("id")?.GetValue(model) as string;
                var label = model.GetType().GetProperty("label")?.GetValue(model) as string;

                Assert.True(!string.IsNullOrEmpty(id), "A make was offered with no id to save.");
                Assert.True(!string.IsNullOrEmpty(label), "A make was offered with nothing to show.");

                offered.Add(id!);
            }

            // EVERY ONE OF THEM, because a make that exists in the catalogue but
            // is not offered can only be reached by editing the database.
            foreach (var model in PrinterModel.Catalogue)
            {
                Assert.True(
                    offered.Contains(model.Id),
                    $"The settings screen is never offered {model.Id}.");
            }

            // AND THE XPRINTER IS FIRST, which is not favouritism: a list is
            // read from the top and that is what is on the desks.
            Assert.Equal(PrinterModel.Xprinter80, offered[0], "The Xprinter is no longer offered first.");
        });

        tests.Add("printing", "an unrecognised make prints rather than failing", () =>
        {
            // ASKED AT THE MOMENT A PATIENT IS STANDING AT THE TILL. A
            // hand-edited row, or a node rolled back to an older build, must
            // print on the commonest printer — never throw on the way to paper.
            Assert.Equal(PrinterModel.Fallback, PrinterModel.Of("a-make-from-the-future").Id);
            Assert.Equal(PrinterModel.Fallback, PrinterModel.Of(null).Id);
            Assert.Equal(PrinterModel.Fallback, PrinterModel.Of("").Id);

            // AND EVERY ENTRY IN THE CATALOGUE IS COHERENT. A model naming a
            // paper or a cut this build does not have would be a dropdown entry
            // that saves and then prints nothing.
            foreach (var model in PrinterModel.Catalogue)
            {
                Assert.True(PaperKind.Known(model.Paper), $"{model.Id} names an unknown paper.");
                Assert.True(CutCommand.Known(model.Cut), $"{model.Id} names an unknown cut.");
                Assert.True(PrinterModel.Known(model.Id), $"{model.Id} is not in PrinterModel.All.");
                Assert.True(
                    PrinterTransport.Known(model.Transport),
                    $"{model.Id} suggests a transport this node cannot reach.");
                Assert.True(model.Hint.Length > 0, $"{model.Id} has nothing to say to the person setting it up.");

                // BIG PAPER HAS NO CUTTER, by definition of being a sheet. A
                // model that said otherwise would put a cut command in a stream
                // that is not ESC/POS at all.
                if (!model.IsThermal)
                {
                    Assert.Equal(CutCommand.None, model.Cut, $"{model.Id} is not a roll but claims a cutter.");
                }
            }

            return Task.CompletedTask;
        });

        tests.Add("printing", "the PDF is a file a reader will open", () =>
        {
            var document = DocumentBuilder.Card(
                HospitalSettings.Empty,

                // BRACKETS IN A NAME, AND THIS IS NOT A CONTRIVED CASE: a
                // newborn is recorded as "MUGISHA (Baby)" before they are
                // named. An unescaped '(' opens a PDF string the reader never
                // sees closed, and the rest of the document silently vanishes.
                new PatientDto { Id = "p1", PatientNo = "TST-1", FullName = "MUGISHA (Baby)" },
                1,
                "TST",
                "2026-12-06 08:00:00",
                "nakato",
                PaperKind.Columns(PaperKind.A4));

            var pdf = Encoding.ASCII.GetString(document.ToPdf());

            Assert.True(pdf.StartsWith("%PDF-1.4", StringComparison.Ordinal), "That is not a PDF.");
            Assert.True(pdf.TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal));
            Assert.True(pdf.Contains("/BaseFont /Courier", StringComparison.Ordinal));
            Assert.True(pdf.Contains(@"MUGISHA \(Baby\)", StringComparison.Ordinal),
                "The brackets in a name were not escaped, so the document is truncated.");

            // THE CROSS-REFERENCE OFFSETS MUST BE EXACT. A reader handed a wrong
            // one reports the file as damaged and shows NOTHING — there is no
            // partial rendering to notice the mistake by, which is why this is
            // checked arithmetically rather than by eye.
            var startxref = Regex.Match(pdf, @"startxref\s+(\d+)");

            Assert.True(startxref.Success, "The PDF has no startxref.");

            var table = int.Parse(startxref.Groups[1].Value, CultureInfo.InvariantCulture);

            Assert.Equal(
                "xref",
                pdf.Substring(table, 4),
                "startxref does not point at the cross-reference table.");

            foreach (var entry in Regex.Matches(pdf, @"^(\d{10}) 00000 n $", RegexOptions.Multiline)
                .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)))
            {
                Assert.True(
                    Regex.IsMatch(pdf[entry..Math.Min(entry + 12, pdf.Length)], @"^\d+ 0 obj"),
                    $"The xref entry at {entry} does not point at an object.");
            }

            return Task.CompletedTask;
        });

        tests.Add("printing", "the folder transport writes the bytes it was given", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var into = Path.Combine(fixture.Folder, "spool");
            var printers = new Printers();

            var delivery = await printers.SendAsync(
                new PrinterTarget
                {
                    Name = "Saved documents",
                    Transport = PrinterTransport.Folder,
                    Address = into,
                    Paper = PaperKind.A4,
                },
                PrintPayload.PdfJob(Encoding.ASCII.GetBytes("%PDF-1.4 pretend"), "receipt R-1"))
                .ConfigureAwait(false);

            Assert.True(delivery.Delivered, delivery.Problem ?? "");
            Assert.True(delivery.Path is not null && File.Exists(delivery.Path));

            Assert.Equal(
                "%PDF-1.4 pretend",
                await File.ReadAllTextAsync(delivery.Path!).ConfigureAwait(false));

            // THE EXTENSION FOLLOWS THE CONTENT, so a folder of these is
            // openable rather than a pile of unidentifiable blobs.
            Assert.True(delivery.Path!.EndsWith(".pdf", StringComparison.Ordinal));
        });

        tests.Add("printing", "a network printer receives the bytes over port 9100", async () =>
        {
            // A REAL SOCKET, NOT A FAKE. This is the transport a hospital
            // actually deploys — every networked ESC/POS printer speaks RAW on
            // 9100 and needs no driver on any workstation — and it is the one
            // thing in this file that a mock cannot establish. A listener on an
            // ephemeral port is the nearest thing to the printer on the desk.
            var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var received = new TaskCompletionSource<byte[]>();

            var listening = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var buffer = new MemoryStream();

                await client.GetStream().CopyToAsync(buffer).ConfigureAwait(false);

                received.TrySetResult(buffer.ToArray());
            });

            try
            {
                var document = DocumentBuilder.Card(
                    HospitalSettings.Empty,
                    new PatientDto { Id = "p1", PatientNo = "TST-000042", FullName = "Over The Wire" },
                    1,
                    "TST",
                    "2026-12-06 08:00:00",
                    "nakato");

                var target = new PrinterTarget
                {
                    Name = "Front desk thermal",
                    Transport = PrinterTransport.Tcp,
                    Address = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture),
                    Paper = PaperKind.Roll80,
                };

                var delivery = await new Printers()
                    .SendAsync(target, document.PayloadFor(target))
                    .ConfigureAwait(false);

                Assert.True(delivery.Delivered, delivery.Problem ?? "");

                var bytes = await received.Task.ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(bytes);

                Assert.True(
                    text.Contains("Over The Wire", StringComparison.Ordinal),
                    "The printer did not receive the document.");

                Assert.True(
                    text.Contains("TST-000042", StringComparison.Ordinal),
                    "The patient number did not reach the printer.");

                // THE CONTROL CODES ARRIVED AS CONTROL CODES. ESC @ opens the
                // stream and GS V cuts the paper; if either had been mangled by
                // an encoding step, a till roll would print them as text and
                // never cut.
                Assert.Equal(0x1B, bytes[0], "The stream does not begin with ESC.");
                Assert.Equal((byte)'@', bytes[1], "The stream does not begin with the initialise command.");
            }
            finally
            {
                listener.Stop();
                await listening.ConfigureAwait(false);
            }
        });

        tests.Add("printing", "an unreachable printer is reported, not thrown", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            // PORT 9 IS THE DISCARD SERVICE and nothing listens on it here, so
            // this is a connection refused — the ordinary "printer is off" case.
            // A result and not an exception, because the caller has something
            // specific to do about it and code that catches to do the ordinary
            // thing ends up catching the programming errors too.
            var delivery = await new Printers(timeout: TimeSpan.FromSeconds(2)).SendAsync(
                new PrinterTarget
                {
                    Name = "Front desk thermal",
                    Transport = PrinterTransport.Tcp,
                    Address = "127.0.0.1:9",
                    Paper = PaperKind.Roll80,
                },
                PrintPayload.EscPosJob([0x1B, (byte)'@'], "test"))
                .ConfigureAwait(false);

            Assert.False(delivery.Delivered, "A socket to a closed port reported success.");
            Assert.True(delivery.Problem is not null && delivery.Problem.Length > 0);

            Assert.True(
                delivery.Problem!.Contains("Front desk thermal", StringComparison.Ordinal),
                "The problem does not name the printer, so a clerk cannot act on it.");
        });

        // ── Delivery, and the copy number ─────────────────────────────────────

        tests.Add("printing", "a printer that is off keeps the document and the copy", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var printer = new FakePrinter { Offline = "The printer is switched off." };
            var (print, patients, _) = await DeskAsync(fixture, printer).ConfigureAwait(false);

            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Queued Card", AgeYears = 20 }, Clerk, default)
                .ConfigureAwait(false);

            var issued = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.False(issued.Delivered, "An offline printer reported a successful print.");
            Assert.Equal(1, issued.Copy);
            Assert.True(issued.JobId is not null, "A failed print was not parked for a retry.");

            // PRN-5: "it never loses the sale". The bytes are in the spool, so
            // the printer coming back is all that is needed.
            Assert.Equal(1, await fixture.CountAsync("node_print_queue").ConfigureAwait(false));

            var waiting = await print.WaitingAsync(Clerk).ConfigureAwait(false);

            Assert.Equal(1, waiting.Waiting);
            Assert.Equal("patient_card", waiting.Jobs[0].Document);
            Assert.True(waiting.Jobs[0].LastError is not null);

            // THE LOG ROW STANDS WHILE THE JOB IS PENDING. The paper is still
            // coming, so the copy number is still spoken for — anything else
            // would let somebody turn a reprint into an original by unplugging
            // the printer, which is the fraud PRN-4 is written against.
            Assert.Equal(1, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));

            // AND IT PRINTS WHEN THE PRINTER COMES BACK, from the stored bytes.
            printer.Offline = null;

            var retried = await print.RetryAsync(issued.JobId!, Clerk).ConfigureAwait(false);

            Assert.True(retried.Delivered, retried.Problem ?? "The retry did not print.");
            Assert.Equal(1, retried.Copy, "The retry changed the copy number.");
            Assert.Equal(0, (await print.WaitingAsync(Clerk).ConfigureAwait(false)).Waiting);

            Assert.True(
                printer.LastText.Contains("Queued Card", StringComparison.Ordinal),
                "The bytes that finally printed are not the document that was rendered.");
        });

        tests.Add("printing", "an abandoned document releases its copy number", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var printer = new FakePrinter { Offline = "The printer is switched off." };
            var (print, patients, _) = await DeskAsync(fixture, printer).ConfigureAwait(false);

            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Never Printed", AgeYears = 33 }, Clerk, default)
                .ConfigureAwait(false);

            var issued = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.False(issued.Delivered);
            Assert.Equal(1, issued.Copy);

            // GIVING UP MEANS THE PRINT DID NOT HAPPEN, so the log row is voided
            // — and CountAsync counts non-voided rows, which is what releases
            // the copy number.
            Assert.True(await print.AbandonAsync(issued.JobId!, Admin).ConfigureAwait(false));

            var voided = await fixture.Database
                .ScalarAsync<long>("SELECT SUM(is_voided) FROM hms_print_log")
                .ConfigureAwait(false);

            Assert.Equal(1L, voided, "An abandoned print left its log row live.");

            // THE WHOLE POINT. Without the void, this second attempt comes out
            // stamped DUPLICATE for a card the patient never received — and on
            // a receipt, that is a dispute with the cashier.
            printer.Offline = null;

            var again = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.True(again.Delivered, again.Problem ?? "");
            Assert.Equal(1, again.Copy, "The reprint of an abandoned document was not an original.");
            Assert.False(again.IsDuplicate, "A document that never printed came out marked DUPLICATE.");

            Assert.False(
                printer.LastText.Contains("DUPLICATE", StringComparison.Ordinal),
                "The paper says DUPLICATE for a document the patient never received.");

            // AND IT IS AUDITED BY NAME, because discarding the hospital's
            // record of a document is an accountable act.
            var action = await fixture.Database
                .ScalarAsync<string>("SELECT action FROM hms_audit_log ORDER BY rev DESC LIMIT 1")
                .ConfigureAwait(false);

            Assert.Equal("print.abandoned", action);
        });

        tests.Add("printing", "a real print records which printer it came out of", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, _) = await DeskAsync(fixture, new FakePrinter()).ConfigureAwait(false);

            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Printed Here", AgeYears = 44 }, Clerk, default)
                .ConfigureAwait(false);

            var issued = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.True(issued.Delivered, issued.Problem ?? "");
            Assert.Equal("Front desk thermal", issued.Printer);

            // PRN-6. This column was a hard-coded null for as long as the
            // browser did the printing, because a print dialogue never tells the
            // page which printer it chose. "Which printer did this come out of"
            // is the first question asked when a receipt cannot be found.
            var recorded = await fixture.Database
                .ScalarAsync<string>("SELECT printer FROM hms_print_log LIMIT 1")
                .ConfigureAwait(false);

            Assert.Equal("Front desk thermal", recorded);
        });

        tests.Add("printing", "with no printer set up the document is still issued", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            // NOTHING IN node_printers. A branch on its first morning has not
            // been set up yet and still has to be able to hand a patient a card
            // — the console puts these lines through the browser's own dialogue.
            var (print, patients, _) = await DeskAsync(fixture, new FakePrinter(), register: false)
                .ConfigureAwait(false);

            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "No Printer Yet", AgeYears = 25 }, Clerk, default)
                .ConfigureAwait(false);

            var issued = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.False(issued.Delivered);
            Assert.True(issued.Problem is not null && issued.Problem.Contains("No printer", StringComparison.Ordinal));
            Assert.True(issued.Lines.Count > 0, "There is nothing for the browser to fall back to.");

            // NOT QUEUED, because there is no printer to wait for and a job here
            // would wait for ever. The log row stands: a false DUPLICATE is a
            // confused patient, a false ORIGINAL is a second first copy.
            Assert.Equal(0, await fixture.CountAsync("node_print_queue").ConfigureAwait(false));
            Assert.Equal(1, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));
        });

        // ── Who may touch the hardware ────────────────────────────────────────

        tests.Add("printing", "only an administrator may re-address a printer", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var service = Printers_(fixture, new FakePrinter());
            var refused = false;

            try
            {
                // A CASHIER IS NOT A TECHNICIAN, and this is not pedantry: a
                // printer's address decides where the hospital's receipts come
                // out. Pointed at a folder they stop printing while still being
                // logged as issued.
                await service.SaveAsync(
                    new SavePrinterRequest
                    {
                        Name = "Mine",
                        Role = PrinterRole.Receipt,
                        Transport = PrinterTransport.Tcp,
                        Address = "10.0.0.9",
                        Paper = PaperKind.Roll80,
                    },
                    Clerk)
                    .ConfigureAwait(false);
            }
            catch (AlfacodeTeam.ServicePlatform.Exceptions.ServiceException exception)
            {
                refused = true;
                Assert.Equal("access.not_permitted", exception.Code);
            }

            Assert.True(refused, "A cashier re-addressed the hospital's receipt printer.");
        });

        tests.Add("printing", "a printer that cannot work is refused at the form", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var service = Printers_(fixture, new FakePrinter());
            var refused = false;

            try
            {
                await service.SaveAsync(
                    new SavePrinterRequest
                    {
                        Name = "Typo",
                        Role = "recipts",
                        Transport = "usb",
                        Address = "",
                        Paper = "80mm",
                    },
                    Admin)
                    .ConfigureAwait(false);
            }
            catch (AlfacodeTeam.ServicePlatform.Exceptions.ServiceException exception)
            {
                refused = true;

                Assert.Equal("printer.invalid", exception.Code);

                var fields = (IReadOnlyDictionary<string, string>)exception.Context["fields"]!;

                // ALL OF THEM AT ONCE, not the first. An operator setting a
                // printer up is at a form, and being told one mistake at a time
                // is four round trips.
                Assert.True(fields.ContainsKey("role"));
                Assert.True(fields.ContainsKey("transport"));
                Assert.True(fields.ContainsKey("paper"));
                Assert.True(fields.ContainsKey("address"));
            }

            Assert.True(refused, "A printer with an unknown transport was saved.");
        });

        tests.Add("printing", "one default per role, kept by the registry", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var registry = new PrinterRegistry(fixture.Database, fixture.Clock);

            var first = await registry.SaveAsync(
                Target(PrinterTransport.Tcp, PaperKind.Roll80) with
                {
                    Name = "Desk one",
                    IsDefault = true,
                }).ConfigureAwait(false);

            await registry.SaveAsync(
                Target(PrinterTransport.Tcp, PaperKind.Roll80) with
                {
                    Name = "Desk two",
                    IsDefault = true,
                }).ConfigureAwait(false);

            // TWO DEFAULTS FOR ONE ROLE IS NOT AN ERROR ANYBODY WOULD NOTICE —
            // the query simply returns whichever sorts first — so the invariant
            // is kept in the registry rather than trusted to a screen.
            var chosen = await registry.ForRoleAsync(PrinterRole.Receipt).ConfigureAwait(false);

            Assert.Equal("Desk two", chosen?.Name);

            var stored = await registry.FindAsync(first.Id).ConfigureAwait(false);

            Assert.False(stored?.IsDefault ?? true, "Two printers are the default for one role.");

            // A DISABLED PRINTER IS SKIPPED BUT AN ENABLED NON-DEFAULT IS NOT: a
            // branch whose default is unplugged should print on the next desk
            // rather than stop taking payments.
            await registry.SaveAsync(chosen! with { IsEnabled = false }).ConfigureAwait(false);

            Assert.Equal(
                "Desk one",
                (await registry.ForRoleAsync(PrinterRole.Receipt).ConfigureAwait(false))?.Name);
        });

        tests.Add("printing", "a test page is not logged as a hospital document", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var printer = new FakePrinter();
            var service = Printers_(fixture, printer);

            var saved = await service.SaveAsync(
                new SavePrinterRequest
                {
                    Name = "Records office laser",
                    Role = PrinterRole.Report,
                    Transport = PrinterTransport.Cups,
                    Address = "office-laser",
                    Paper = PaperKind.A4,
                },
                Admin)
                .ConfigureAwait(false);

            var page = await service.TestAsync(saved.Id, Admin).ConfigureAwait(false);

            Assert.True(page.Delivered, page.Problem ?? "");

            // hms_print_log IS THE HOSPITAL'S RECORD OF DOCUMENTS IT ISSUED. A
            // test page is not a document: rows with no patient and no visit in
            // the evidence trail a dispute is settled from, and a printer tested
            // twice would show up as a DUPLICATE of nothing.
            Assert.Equal(0, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));

            // IT IS AUDITED, because somebody made a machine put paper out.
            var action = await fixture.Database
                .ScalarAsync<string>("SELECT action FROM hms_audit_log ORDER BY rev DESC LIMIT 1")
                .ConfigureAwait(false);

            Assert.Equal("printer.tested", action);

            // THE PAGE SAYS HOW THE PRINTER IS SET UP, which is what makes it
            // worth printing: half of all printer faults are a right printer at
            // a wrong address or a roll laid out at the wrong width.
            Assert.True(printer.LastText.Contains("office-laser", StringComparison.Ordinal));
            Assert.True(printer.LastText.Contains("a4", StringComparison.Ordinal));
        });

        tests.Add("printing", "the console is offered the vocabulary the server enforces", () =>
        {
            // THE SETTINGS SCREEN'S DROPDOWNS COME FROM HERE. A console carrying
            // its own copy of the list would offer a transport this build cannot
            // reach, and the failure would land at the moment a patient waits.
            foreach (var transport in PrinterTransport.All)
            {
                Assert.True(PrinterTransport.Known(transport));
            }

            foreach (var paper in PaperKind.All)
            {
                Assert.True(PaperKind.Known(paper));
                Assert.True(PaperKind.Columns(paper) >= EscPos.Roll58Width);
            }

            Assert.False(PrinterTransport.Known("usb"));
            Assert.False(PaperKind.Known("80mm"));
            Assert.False(PrinterRole.Known("recipts"));

            // A ROLL TAKES CONTROL CODES AND A PAGE DOES NOT. Everything in
            // PrintableDocument.PayloadFor turns on this one predicate.
            Assert.True(PaperKind.IsRoll(PaperKind.Roll80));
            Assert.True(PaperKind.IsRoll(PaperKind.Roll58));
            Assert.False(PaperKind.IsRoll(PaperKind.A4));
            Assert.False(PaperKind.IsRoll(PaperKind.A5));

            return Task.CompletedTask;
        });
    }

    /// <summary>Reception: 'patients' and 'visits' are A for the cashier role.</summary>
    private static readonly Caller Clerk = new()
    {
        UserId = "clerk-1",
        Username = "nakato",
        Roles = ["cashier"],
    };

    /// <summary>'admin' is A for the admin role and for nobody below it.</summary>
    private static readonly Caller Admin = new()
    {
        UserId = "admin-1",
        Username = "okello",
        Roles = ["admin"],
    };

    /// <summary>A document to send somewhere — the words do not matter here.</summary>
    private static PrintableDocument Anything() => DocumentBuilder.Card(
        HospitalSettings.Empty,
        new PatientDto { Id = "p1", PatientNo = "TST-1", FullName = "Any Body" },
        1,
        "TST",
        "2026-12-22 08:00:00",
        "nakato");

    /// <summary>A thermal printer of a given make, on the paper that make holds.</summary>
    private static PrinterTarget Roll(string model, bool cut = true, bool drawer = false) => new()
    {
        Name = "Front desk thermal",
        Role = PrinterRole.Receipt,
        Transport = PrinterTransport.Tcp,
        Address = "10.0.0.31:9100",
        Paper = PrinterModel.Of(model).Paper,
        Model = model,
        CutPaper = cut,
        OpenDrawer = drawer,
    };

    /// <summary>Where a byte sequence starts in a stream, or -1.</summary>
    /// <remarks>
    /// ON THE BYTES AND NOT ON THE TEXT. A cut command decoded as characters is
    /// "\x1DV B \0", which a test can match by accident against a receipt that
    /// merely contains a V; the control codes are what the printer reads.
    /// </remarks>
    private static int IndexOf(byte[] stream, byte[] sequence)
    {
        for (var start = 0; start + sequence.Length <= stream.Length; start++)
        {
            var matched = true;

            for (var offset = 0; offset < sequence.Length; offset++)
            {
                if (stream[start + offset] != sequence[offset])
                {
                    matched = false;

                    break;
                }
            }

            if (matched)
            {
                return start;
            }
        }

        return -1;
    }

    private static bool Carries(byte[] stream, byte[] sequence) => IndexOf(stream, sequence) >= 0;

    private static PrinterTarget Target(string transport, string paper) => new()
    {
        Name = "Front desk thermal",
        Role = PrinterRole.Receipt,
        Transport = transport,
        Address = transport == PrinterTransport.Tcp ? "10.0.0.31:9100" : "front-desk",
        Paper = paper,
    };

    /// <summary>A desk with a receipt printer registered on it.</summary>
    private static async Task<(PrintService Print, PatientService Patients, PrinterRegistry Registry)> DeskAsync(
        Fixture fixture,
        IPrinterPort printer,
        bool register = true)
    {
        var registry = new PrinterRegistry(fixture.Database, fixture.Clock);

        if (register)
        {
            await registry
                .SaveAsync(Target(PrinterTransport.Tcp, PaperKind.Roll80) with { IsDefault = true })
                .ConfigureAwait(false);
        }

        var patients = new PatientRepository(fixture.Database);
        var sequence = new NumberSequence(fixture.Database, fixture.Clock);

        var print = new PrintService(
            patients,
            new VisitRepository(fixture.Database),
            new PrintLogRepository(fixture.Database),
            new DocumentRepository(fixture.Database),
            new SettingsRepository(fixture.Database),
            registry,
            new PrintQueue(fixture.Database, fixture.Clock),
            printer,
            fixture.Work,
            fixture.Audit,
            fixture.Permits,
            "TST",
            fixture.BranchId);

        return (
            print,
            new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "TST"),
            registry);
    }

    private static PrinterService Printers_(Fixture fixture, IPrinterPort printer) =>
        new(
            new PrinterRegistry(fixture.Database, fixture.Clock),
            new SettingsRepository(fixture.Database),
            printer,
            fixture.Work,
            fixture.Audit,
            fixture.Permits,
            fixture.BranchId);

    /// <summary>The cloud's source, when its repository is checked out beside this one.</summary>
    private static string? PhpSource(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "..", "..",
            "PLUGINS", "PHP", "hkm-plugin-hospital",
            relative));

        return File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
