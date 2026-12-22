using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.Json;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Node;
using Hospital.Node.Setup;

namespace Hospital.Tests.Unit;

/// <summary>
/// The console this node serves to a browser.
/// </summary>
/// <remarks>
/// <para>
/// WHAT IS WORTH TESTING HERE IS NOT WHAT IT LOOKS LIKE. Appearance is checked by
/// opening it; these pin the three things that break silently and are discovered
/// by a receptionist rather than by a compiler:
/// </para>
/// <list type="bullet">
/// <item>a file stops being embedded, and the console is a blank page;</item>
/// <item>a file is renamed on one side only, and the page loads with no styles
/// or no script — which looks like the node being broken;</item>
/// <item>somebody adds a font, an icon set or a framework from a CDN, and the
/// console silently stops working in exactly the situation this whole node
/// exists for: no internet.</item>
/// </list>
/// </remarks>
public static class ConsoleTests
{
    private static readonly string[] Assets = ["ui/index.html", "ui/console.css", "ui/console.js"];

    public static void Register(TestRegistry tests)
    {
        tests.Add("console", "every asset is embedded in the node assembly", async () =>
        {
            await Task.CompletedTask;

            foreach (var name in Assets)
            {
                var text = Read(name);

                Assert.True(
                    text.Length > 0,
                    $"The console asset [{name}] is embedded but empty.");
            }
        });

        tests.Add("console", "the console answers at / and under /ui", async () =>
        {
            await Task.CompletedTask;

            var table = new RouteBuilder().AddConsole().Build();

            foreach (var path in new[] { "/", "/ui/console.css", "/ui/console.js" })
            {
                Assert.True(
                    table.Match("GET", path).Found,
                    $"The console does not answer GET {path}, which its own markup asks for.");
            }

            // Nothing else: there is no catch-all under /ui, so a file that is
            // not one of the three never reaches a lookup at all.
            Assert.False(
                table.Match("GET", "/ui/console.js.map").Found,
                "Something under /ui matches beyond the three declared assets.");
        });

        /*
         * THE ONE THAT CATCHES A RENAME. The markup names the files it needs and
         * the route table decides what exists; nothing makes the two agree, and
         * when they disagree the page loads with a 200 and no styling — which
         * reads as "the node is broken", not "a path is wrong".
         */
        tests.Add("console", "every file the markup asks for is a route that exists", async () =>
        {
            await Task.CompletedTask;

            var table = new RouteBuilder().AddConsole().Build();
            var html = Code(Read("ui/index.html"));
            var asked = new List<string>();

            foreach (Match match in Regex.Matches(html, """(?:href|src)\s*=\s*"([^"]+)"""))
            {
                var reference = match.Groups[1].Value;

                // A data: URI is the inline favicon and asks the node for nothing.
                if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                asked.Add(reference);

                Assert.True(
                    reference.StartsWith('/'),
                    $"The console markup asks for [{reference}], which is not an absolute path on this node.");

                Assert.True(
                    table.Match("GET", reference).Found,
                    $"The console markup asks for [{reference}] and no route serves it. "
                    + "A file was renamed on one side only.");
            }

            Assert.True(asked.Count >= 2, "The markup asked for no stylesheet or script at all.");
        });

        /*
         * EVERY $('id') THE SCRIPT REACCHES FOR MUST EXIST IN THE MARKUP.
         *
         * THIS IS THE DEFECT CLASS THIS WHOLE CONSOLE IS EXPOSED TO. The script
         * and the markup are two files with no compiler between them, so a
         * renamed id is a TypeError at the moment somebody clicks a button —
         * which on this console means a nurse pressing "Save vitals" and
         * nothing happening, with the reason only in a dev console nobody has
         * open. Nothing else in this suite can see it.
         */
        tests.Add("console", "every id the script reaches for is in the markup", async () =>
        {
            await Task.CompletedTask;

            var html = Read("ui/index.html");
            var js = Code(Read("ui/console.js"));

            var present = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match match in Regex.Matches(html, "id\\s*=\\s*\"([^\"]+)\""))
            {
                present.Add(match.Groups[1].Value);
            }

            Assert.True(present.Count > 20, "Hardly any ids were parsed out of the markup.");

            var wanted = new HashSet<string>(StringComparer.Ordinal);

            // $('literal') only. A computed id — $(m.id), $('e-' + name) — is
            // built at run time from a list this test cannot evaluate, and
            // guessing at it would produce false alarms rather than findings.
            foreach (Match match in Regex.Matches(js, @"\$\(\s*'([A-Za-z0-9_-]+)'\s*\)"))
            {
                wanted.Add(match.Groups[1].Value);
            }

            Assert.True(wanted.Count > 20, "Hardly any $('id') calls were parsed out of the script.");

            var missing = new List<string>();

            foreach (var id in wanted)
            {
                if (!present.Contains(id))
                {
                    missing.Add(id);
                }
            }

            Assert.Equal(
                0,
                missing.Count,
                "The script reaches for id(s) the markup does not have: " + string.Join(", ", missing)
                + ". That is a TypeError the moment the code path runs.");
        });

        /*
         * EVERY api() PATH THE SCRIPT CALLS MUST MATCH A REAL ROUTE, WITH THE
         * RIGHT METHOD.
         *
         * A path that exists under a different VERB is the worst version of
         * this: the route table matches nothing, the node answers 404 (or 405),
         * and the screen shows an error that reads like a server fault. The
         * method is checked, not just the path.
         */
        tests.Add("console", "every URL the script calls is a route, under that method", async () =>
        {
            await Task.CompletedTask;

            // NO MODULES AND NO PORTS. Only the route TABLE is under test, and
            // HospitalApi.Build declares it from literals — so registering the
            // clinical module would mean binding a database to answer a
            // question about URLs. Same as RoutingTests.Table().
            var kernel = Kernel.Configure().WithApplicationName("ConsoleTests").Build();
            var table = HospitalApi.Build(kernel.Actions, JsonFactory.From(kernel.Config));

            var calls = ApiCalls(Code(Read("ui/console.js")));

            Assert.True(calls.Count >= 8, $"Only {calls.Count} api() call(s) were parsed; the scanner has drifted.");

            // BOTH BASES, OR THE SCANNER IS ONLY HALF A TEST. The console talks
            // to /api/hms for the hospital's data and /api/node for this
            // computer's printers; a regex that silently stopped matching one of
            // the two helpers would leave those routes unchecked while the test
            // went on passing.
            Assert.True(
                calls.Exists(call => call.Path.StartsWith("/api/hms/", StringComparison.Ordinal)),
                "No /api/hms call was parsed at all.");

            Assert.True(
                calls.Exists(call => call.Path.StartsWith("/api/node/", StringComparison.Ordinal)),
                "No /api/node call was parsed, so no printer route is covered by this test.");

            foreach (var (method, path) in calls)
            {
                Assert.True(
                    table.Match(method, path).Found,
                    $"The console calls [{method} {path}] and no route matches it. "
                    + "A verb or a path was changed on one side only.");
            }
        });

        /*
         * THE OFFLINE GUARANTEE, AS A TEST. This node's reason to exist is a
         * hospital whose line is down. A console that fetched a font, an icon
         * set or a framework from the internet would be degraded or broken at
         * precisely that moment, and it is the single easiest thing to add by
         * habit — so it fails the suite instead.
         */
        /*
         * TWO NUMBERS THAT MUST AGREE, AND NOTHING ELSE MAKES THEM.
         *
         * The repository clamps a search to 200 rows. The console pages by 25
         * and asks for one more than it shows to learn whether there IS more —
         * which stops being true at the clamp, because asking for 201 returns
         * 200. So the console carries the ceiling as its own constant and stops
         * offering "show more" there, saying instead that the list is capped.
         *
         * If somebody raises the clamp and not the constant, the console goes
         * on claiming the list is capped at 200 when it is not. If somebody
         * lowers it, the console offers a "show more" that returns the same
         * rows for ever. Both are quiet, and both are a receptionist concluding
         * a patient is not on record. This test is the only thing that notices.
         */
        /*
         * THE DESTRUCTIVE ACTION MUST ASK.
         *
         * `cancelled` is in VisitStatus.Onward from every non-final status, so
         * the server sends it in nextStatuses alongside "Lab done" and the
         * console drew it in the same btn-small. [Cancelled] = [] and IsFinal
         * true, so the visit can never be reopened — one mis-tap at a reception
         * desk cost a visit and its number. Removing a PRINTER asked for
         * confirmation; this did not.
         */
        tests.Add("console", "cancelling a visit asks first and is styled as destructive", async () =>
        {
            var js = Code(Read("ui/console.js"));

            var move = Regex.Match(js, @"function moveVisit\s*\([^)]*\)\s*\{(.*?)\n  \}", RegexOptions.Singleline);

            Assert.True(move.Success, "moveVisit() is no longer declared the way this test finds it.");

            Assert.True(
                move.Groups[1].Value.Contains("window.confirm", StringComparison.Ordinal),
                "moveVisit() no longer calls window.confirm. Cancelling a visit is the only "
                + "irreversible action on this console — VisitStatus has [Cancelled] = [] and "
                + "IsFinal true — and it sits in the ordinary \"Send to\" row beside the step "
                + "somebody meant to take. If the confirmation has moved, move this test with it.");

            Assert.True(
                move.Groups[1].Value.Contains("'cancelled'", StringComparison.Ordinal),
                "moveVisit() confirms, but no longer on 'cancelled' specifically. A prompt on "
                + "every queue move would be trained away within a shift.");

            Assert.True(
                js.Contains("btn-danger", StringComparison.Ordinal),
                "Nothing in the console uses btn-danger any more. Cancel and Void vitals were "
                + "drawn in the same btn-small as the ordinary next step.");

            await Task.CompletedTask;
        });

        /*
         * NO BUTTON MAY ANSWER 403.
         *
         * VisitStatus.NextFrom(status) takes no roles, so nextStatuses is the
         * same list for everybody — while VisitService calls
         * permit.Require("visits", AccessLevel.Create) before it ever consults
         * MayMove. Drawn ungated, owner, bloodbank and records (visits: view)
         * each got a row of buttons where every one failed.
         */
        tests.Add("console", "the Send to buttons are gated on visits:create", async () =>
        {
            var js = Code(Read("ui/console.js"));

            var gated = Regex.IsMatch(
                js,
                @"may\(\s*'visits'\s*,\s*'create'\s*\)\s*\?\s*\(?\s*visit\.nextStatuses");

            Assert.True(
                gated,
                "The \"Send to\" group is drawn from visit.nextStatuses without checking "
                + "may('visits', 'create'). VisitService refuses the move for any role holding "
                + "only visits:view — owner, bloodbank and records — so every button in that "
                + "row answers 403 for them, which is the exact thing applyPermissions() "
                + "exists to prevent.");

            await Task.CompletedTask;
        });

        /*
         * THE SAME DEFECT, IN THE OTHER CONTROL THAT MOVES A VISIT.
         *
         * maySendAnywhere() checked SRS 4.2's role list alone — and owner is on
         * that list while holding only visits:view. So an owner was offered
         * "Elsewhere…" and every queue behind it, all of which the node then
         * refuses at permit.Require("visits", AccessLevel.Create). A role list
         * standing in for the permission the server actually checks is the
         * shape of this bug; both gates have to be present.
         */
        tests.Add("console", "the manual send checks the permission, not just the role", async () =>
        {
            var js = Code(Read("ui/console.js"));

            var body = Regex.Match(
                js,
                @"function maySendAnywhere\s*\(\s*\)\s*\{(.*?)\n  \}",
                RegexOptions.Singleline);

            Assert.True(body.Success, "maySendAnywhere() is no longer declared the way this test finds it.");

            Assert.True(
                Regex.IsMatch(body.Groups[1].Value, @"may\(\s*'visits'\s*,\s*'create'\s*\)"),
                "maySendAnywhere() decides on the role list alone. owner is in "
                + "MAY_SEND_ANYWHERE and holds only visits:view, so \"Elsewhere…\" and every "
                + "queue behind it answer 403 — the same defect the \"Send to\" group had.");

            await Task.CompletedTask;
        });

        /*
         * ONE VOCABULARY FOR ELAPSED TIME.
         *
         * waiting() returned hours with no ceiling, so a week-old visit read
         * "170 h" on the same row as "taken 7 days ago" from ago().
         */
        tests.Add("console", "a long wait is said in days, as ago() already said it", async () =>
        {
            var js = Code(Read("ui/console.js"));

            var waiting = Regex.Match(js, @"function waiting\s*\([^)]*\)\s*\{(.*?)\n  \}", RegexOptions.Singleline);

            Assert.True(waiting.Success, "waiting() is no longer declared the way this test finds it.");

            Assert.True(
                waiting.Groups[1].Value.Contains("day", StringComparison.Ordinal),
                "waiting() never says \"day\". It returned bare hours past its 8-hour branch, "
                + "so a visit left open over a weekend read \"170 h\" while the vitals line on "
                + "the same row said \"taken 7 days ago\" — one duration, two renderings.");

            await Task.CompletedTask;
        });

        /*
         * THE PERMISSION LIST NAMES ONLY WHAT THIS CONSOLE DRAWS.
         *
         * The cloud's matrix covers 28 modules; this node has four tabs. Printed
         * raw, it told a lab technician she could reach "bloodbank (create)" and
         * a records officer "dhis2 (all)" — fifteen promises, three tabs.
         */
        tests.Add("console", "every module offered on This node is one the console gates on", async () =>
        {
            var js = Code(Read("ui/console.js"));

            var declared = Regex.Match(js, @"NODE_MODULES\s*=\s*\[(.*?)\]", RegexOptions.Singleline);

            Assert.True(declared.Success, "The console no longer declares NODE_MODULES.");

            var listed = Regex.Matches(declared.Groups[1].Value, @"'([a-z]+)'")
                .Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.Ordinal);

            var gatedOn = Regex.Matches(js, @"may\(\s*'([a-z]+)'")
                .Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.Ordinal);

            var promised = listed.Except(gatedOn).OrderBy(x => x, StringComparer.Ordinal).ToList();

            Assert.True(
                promised.Count == 0,
                $"\"On this console you may\" offers [{string.Join(", ", promised)}], which no "
                + "may() call anywhere in the console gates on — so it names a capability with "
                + "no screen behind it. That is what the raw matrix dump did.");

            var hidden = gatedOn.Except(listed).OrderBy(x => x, StringComparer.Ordinal).ToList();

            Assert.True(
                hidden.Count == 0,
                $"The console gates on [{string.Join(", ", hidden)}] but never lists it, so "
                + "somebody refused a control has no way to see why.");

            await Task.CompletedTask;
        });

        /*
         * EVERY CALL THIS CONSOLE MAKES ON A TIMER DECLARES ITSELF.
         *
         * THE DEFECT THIS EXISTS FOR HAS ALREADY HAPPENED ONCE, in the cloud and
         * then again here: the fifteen-minute sign-out is measured on the server
         * from the last sign of a person, every authenticated request counted,
         * and this console polls its queue tiles and its sync chip every twenty
         * seconds — so a reception terminal left open was signed in all night
         * and the timeout only ever fired on a closed browser.
         *
         * A forgotten `true` on one call inside the timer re-breaks it SILENTLY:
         * the console looks right, the sign-out never comes, and nothing fails.
         * Nothing but this can see it.
         */
        tests.Add("console", "nothing the console polls for counts as somebody being there", async () =>
        {
            var js = Code(Read("ui/console.js"));

            Assert.Contains(js, "X-Hms-Activity");

            // ANCHORED ON THE DECLARATION, NOT THE NAME. `startPolling` is
            // CALLED before it is declared, and a scan from the first mention
            // would read the block after the call site — a different function
            // entirely, and a test that passes on code it never saw.
            foreach (var name in new[] { "function startPolling", "'visibilitychange'" })
            {
                var body = Block(js, name);

                foreach (Match call in Regex.Matches(body, @"(refreshQueues|refreshChip|refreshNode)\(([^)]*)\)"))
                {
                    Assert.True(
                        call.Groups[2].Value.Contains("true", StringComparison.Ordinal),
                        $"'{call.Value}' runs on a timer inside {name} and does not declare itself "
                        + "background, so it slides the server's idle window and the console is "
                        + "never signed out.");
                }
            }

            await Task.CompletedTask;
        });

        /*
         * A DOTTED HEAD NAME IS THE CLOUD'S BUNDLE, FLATTENED, and four record
         * types depend on it: a visit, an ANC pregnancy, a DHIS2 return and a
         * delivery all name their heading fields `visit.status`,
         * `pregnancy.edd`, `return.period` — because the cloud answers those
         * details as a bundle keyed by the thing being shown. This node answers
         * one record, so the same field arrives as plain `status`.
         *
         * Before the fallback, every field at the top of those four records drew
         * `record['visit.status']`, which is undefined here: an em dash under a
         * label reading "Visit.status", on a record whose row carried the value
         * all along. The declaration cannot be edited to fix it — the head names
         * are GENERATED from the cloud — so the reader has to give way.
         */
        tests.Add("console", "a record's heading reads a dotted cloud field off the flat row", () =>
        {
            var js = Code(Read("ui/console.js"));

            Assert.Contains(js, "function field(column)");
            Assert.Contains(js, "function valueOf(record, column)");

            // THE HEAD MUST GO THROUGH BOTH. A fallback nothing calls is a
            // fallback that does not exist, and this is the one block that has
            // to call it — the grid names its own columns and the panels name
            // theirs.
            var head = Block(js, "function renderRecord");

            Assert.Contains(head, "valueOf(record, column)");
            Assert.Contains(head, "heading(field(column))");

            // AND IT IS A FALLBACK, NOT A REWRITE: a record that really carries
            // the dotted key keeps it.
            Assert.Contains(
                Block(js, "function valueOf"),
                "if (record[column] !== undefined) { return record[column]; }");

            return Task.CompletedTask;
        });

        tests.Add("console", "a bill, a receipt, a prescription and a till all offer a Print button", () =>
        {
            var js = Code(Read("ui/console.js"));
            var table = Block(js, "var PRINTABLE");

            // ── EACH DOCUMENT ON ITS OWN RECORD ────────────────────────────
            //
            // A receipt is keyed on the PAYMENT and not the bill: a part-paid
            // bill has several, each with its own copy count, and keying them
            // on the bill would stamp the second payment's receipt DUPLICATE.
            Assert.Contains(table, "'/bills/' + encodeURIComponent(id) + '/invoice'");
            Assert.Contains(table, "'/payments/' + encodeURIComponent(id) + '/receipt'");
            Assert.Contains(table, "'/prescriptions/' + encodeURIComponent(id) + '/print'");
            Assert.Contains(table, "'/shifts/' + encodeURIComponent(id) + '/summary'");

            // ── IT IS DRAWN IN BOTH PLACES THE CASHIER LOOKS ───────────────
            //
            // The change request puts it on the LIST. A button only on the
            // record would mean opening every bill to print it.
            Assert.Contains(Block(js, "function grid"), "head.appendChild(el('th', 'col-print', 'Print'));");
            Assert.Contains(Block(js, "function renderRecord"), "printButton(kind, view.record.id, false)");

            // ── AND NOT ON A ROW SOMEBODY REVERSED ─────────────────────────
            //
            // A receipt for a voided payment is a document the hospital has
            // withdrawn; handing one over is worse than having no button.
            Assert.Contains(Block(js, "function grid"), "if (!row.is_voided) { cell.appendChild(printButton(");

            // ── PRESSING IT MUST NOT NAVIGATE ──────────────────────────────
            //
            // The row itself opens the record, so without this the cashier
            // would leave the list and the toast confirming the print would
            // land on another screen.
            Assert.Contains(Block(js, "function printButton"), "event.stopPropagation();");

            return Task.CompletedTask;
        });

        tests.Add("console", "a list says when, in the hospital's own time and its own word", () =>
        {
            var js = Code(Read("ui/console.js"));

            // ── THE COLUMN IS THERE AT ALL ─────────────────────────────────
            //
            // Item 6 asked for the date and time on "patient grids, visit lists
            // and alerts". The node draws whatever the cloud's `row.meta`
            // names, so this is really a check on the generated manifest: a
            // regeneration that dropped it would leave the lists silent.
            foreach (var screen in new[] { "patients", "visits", "notifications" })
            {
                var row = Hospital.Screens.Application.DeclarationLoader.Current.Screens[screen].Row;

                Assert.NotNull(row);
                Assert.True(
                    row!.Meta.Contains("created_at", StringComparer.Ordinal),
                    $"the {screen} list no longer says when a row was recorded.");
            }

            // ── AND IT IS READ IN THE CLINIC'S OWN TIME ────────────────────
            //
            // Every stamp this node stores is UTC. Printed raw it puts a
            // Kampala desk three hours in the past, which is the exact question
            // the column was added to answer.
            Assert.Contains(Block(js, "function cellText"), "STAMP.test(value)");
            Assert.Contains(Block(js, "function stampText"), "toLocaleTimeString");
            Assert.Contains(Block(js, "function stampText"), "parseUtc(value)");

            // The match is the stored shape, not a column name: `SELECT t.*`
            // means a column the cloud adds tomorrow arrives untouched, and a
            // name list would be one migration behind for ever.
            Assert.Contains(js, "var STAMP = /^\\d{4}-\\d{2}-\\d{2} \\d{2}:\\d{2}:\\d{2}$/;");

            // ── "RECORDED", NOT "CREATED AT" ───────────────────────────────
            //
            // A patient was not created, they were registered. The cloud chose
            // one word true of a patient, a visit and an alert alike.
            Assert.Contains(Block(js, "var HEADINGS"), "created_at: 'Recorded'");
            Assert.Contains(Block(js, "function heading"), "HEADINGS[column]");

            // AND IT DID NOT TAKE A NAME ALREADY IN USE. `var LABELS` is the
            // queue-tile table at the top of this file and both live in one
            // IIFE scope, so a second `var LABELS` would silently replace it —
            // the tiles would then be labelled with column headings.
            Assert.Equal(1, Regex.Matches(js, @"\bvar LABELS\b").Count,
                "two top-level `var LABELS` declarations share one scope; the later one wins.");

            return Task.CompletedTask;
        });

        tests.Add("console", "the alert count is the alerts screen's own query, and rings on a rise", () =>
        {
            var js = Code(Read("ui/console.js"));

            // ── ONE DEFINITION OF "UNREAD, FOR ME" ─────────────────────────
            //
            // The badge asks the notifications SCREEN for one row and reads its
            // total. A second counting query would be a second copy of that
            // sentence, and the two drift — which is the fault the cloud
            // measured, a badge stuck at fifty because it counted a page.
            Assert.Contains(
                Block(js, "function refreshAlerts"),
                "'/console/screens/notifications?page=1&size=1'");

            // AND THAT QUERY REALLY IS SCOPED TO THE PERSON AND TO UNREAD, so
            // the badge cannot be counting the whole table.
            var spec = Hospital.Screens.Application.DeclarationLoader.Current.Queries["notifications"];

            Assert.NotNull(spec.Where);
            Assert.Contains(spec.Where!, "read_at is null");
            Assert.Contains(spec.Where!, ":user");

            // ── THE SOUND IS A RISE, NOT A STATE ───────────────────────────
            //
            // Never on the first value: a console opened to four waiting alerts
            // is reading a list, not being interrupted, and a chime every time
            // the tab is reopened is how the sound gets turned off for good.
            var show = Block(js, "function showAlertCount");

            Assert.Contains(show, "if (was !== null && unread > was) { chime(); }");
            Assert.Contains(Block(js, "function loadNav"), "alertState.seen = null;");

            // ── A FAILED POLL IS NOT AN EMPTY QUEUE ────────────────────────
            //
            // Zeroing the badge in the catch would tell a nurse her alerts were
            // clear because a request timed out.
            Assert.True(
                !Block(js, "function refreshAlerts").Contains("showAlertCount(0)", StringComparison.Ordinal),
                "a failed alert poll clears the badge, which reads as 'nothing waiting'.");

            // ── AND THE SOUND IS SYNTHESISED, NOT FETCHED ──────────────────
            //
            // No node asset may reach the internet, and a .wav would be a
            // fourth file to embed and serve for a third of a second of sound.
            Assert.Contains(Block(js, "function chime"), "createOscillator()");

            return Task.CompletedTask;
        });

        tests.Add("console", "the sidebar names the hospital by its short name", () =>
        {
            var js = Code(Read("ui/console.js"));
            var where = Block(js, "function rememberWhere");

            // THE ORDER IS THE WHOLE FIX. `short` first, `name` only as the
            // fallback for a cloud older than plugin v1.9.0 — the other way
            // round is the bug item 10 reported, a 240px menu holding "Red Sea
            // Specialized Medical Service".
            Assert.Contains(where, "block.short || block.name");

            // AND A CLOUD THAT SENDS NEITHER MUST NOT THROW ON THE SIGN-IN
            // PATH, which is the one action nobody at a desk can work around.
            Assert.Contains(Block(js, "function settingBlock"), "return {};");

            return Task.CompletedTask;
        });

        tests.Add("console", "no two functions in the console share a name", () =>
        {
            // A SECOND `function field(...)` REPLACED THE FIRST FOR THE WHOLE
            // CONSOLE: declarations are hoisted and the last one wins, silently.
            // Every record page then threw "reading 'toLowerCase'" — from the
            // first commit until the till work found it.
            var js = Read("ui/console.js");
            var twice = Regex.Matches(js, @"^  function ([A-Za-z0-9_$]+)\(", RegexOptions.Multiline)
                .Select(m => m.Groups[1].Value)
                .GroupBy(name => name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToList();

            Assert.True(twice.Count == 0, "declared more than once: " + string.Join(", ", twice));

            return Task.CompletedTask;
        });

        tests.Add("console", "the hospital picks the colour, the machine picks the brightness", () =>
        {
            var js = Code(Read("ui/console.js"));
            var css = Read("ui/console.css");

            // ── FOUR NAMES, THE CLOUD'S, CLOSED AT BOTH ENDS ───────────────
            foreach (var scheme in new[] { "slate", "maroon", "blue", "green" })
            {
                Assert.Contains(css, "[data-scheme=\"" + scheme + "\"]");
            }

            Assert.Contains(js, "var SCHEMES = ['slate', 'maroon', 'blue', 'green'];");

            // The set is re-checked before it reaches the attribute: an unknown
            // name would leave the menu painted with tokens nothing defines,
            // which is invisible writing rather than a wrong colour.
            Assert.Contains(
                Block(js, "function applyScheme"),
                "if (SCHEMES.indexOf(name) < 0) { root.removeAttribute('data-scheme'); }");

            // ── THE TWO SETTINGS DO NOT COLLIDE ────────────────────────────
            //
            // light/dark is this machine's and lives on data-theme; the
            // hospital's colour is data-scheme. One attribute for both would
            // mean the cloud could overrule a night nurse, or she could
            // overrule the hospital's identity.
            Assert.Contains(Block(js, "function applyTheme"), "data-theme");
            Assert.True(
                !Block(js, "function applyScheme").Contains("data-theme", StringComparison.Ordinal),
                "the hospital's colour is being written to data-theme, which is the machine's "
                    + "own light/dark setting.");

            // ── AND THE SIDEBAR ACTUALLY SPENDS THE TOKENS ─────────────────
            //
            // Four blocks nothing reads is a setting that silently does
            // nothing, which is the failure mode this whole seam exists to
            // avoid: `.side` was the WinForms white of every other panel.
            Assert.Contains(css, "background: var(--side-bg);");
            Assert.Contains(css, "color: var(--side-ink);");

            // Turning it off in the cloud has to reach the branch: the last
            // colour we were told about would leave one machine maroon for as
            // long as nobody reinstalled it.
            Assert.Contains(
                Block(js, "function rememberScheme"),
                "else { localStorage.removeItem(SCHEME_KEY); }");

            return Task.CompletedTask;
        });

        tests.Add("console", "the console's search ceiling is the repository's", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var declared = Regex.Match(Code(Read("ui/console.js")), @"FIND_CEILING\s*=\s*(\d+)");

            Assert.True(declared.Success, "The console no longer declares FIND_CEILING.");

            var ceiling = int.Parse(declared.Groups[1].Value, CultureInfo.InvariantCulture);

            // One more than the console believes it can get.
            for (var i = 0; i < ceiling + 1; i++)
            {
                await fixture.SeedAsync(
                    "hms_patients",
                    Guid.NewGuid().ToString(),
                    1,
                    "2026-01-01 00:00:00",
                    ("patient_no", "P" + i.ToString("D5", CultureInfo.InvariantCulture)),
                    ("full_name", "Namanya Test"));
            }

            var repository = new PatientRepository(fixture.Database);

            // Asked for far more than the clamp allows.
            var found = await repository.SearchAsync("Namanya", ceiling * 3);

            Assert.True(
                found.Count == ceiling,
                $"The console believes the node returns at most {ceiling} patients, and it "
                + $"returned {found.Count}. One side's number was changed without the other, "
                + "so the console's \"this list is capped\" notice is now a lie in one "
                + "direction or the other.");
        });

        tests.Add("console", "no console asset reaches the internet", async () =>
        {
            await Task.CompletedTask;

            foreach (var name in Assets)
            {
                var text = Read(name);

                foreach (Match match in Regex.Matches(text, @"(?i)\b(?:https?:)?//[A-Za-z0-9.-]+\.[A-Za-z]{2,}"))
                {
                    var found = match.Value;

                    // A URL inside a comment is prose, not a request. The only
                    // ones here are the XML-namespace URI of the inline SVG and
                    // the schema references in comments.
                    if (found.Contains("www.w3.org", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    Assert.Fail(
                        $"The console asset [{name}] refers to [{found}]. This console must load "
                        + "nothing from the internet — the node exists for the days there is none.");
                }
            }
        });

        /*
         * ── THE FIRST-OPEN SETUP SCREEN ───────────────────────────────────
         *
         * EVERY BOX ON IT IS WIRED THROUGH AN ID, and an id is the one kind of
         * reference nothing checks: a renamed input makes $('port') return null,
         * and the failure is a save that silently leaves one setting out — a
         * node bound to a port nobody chose, which looks exactly like a node
         * that was configured correctly. There is no compiler on this seam, so
         * there is a test on it.
         */
        tests.Add("console", "every box the setup screen reads exists in its markup", async () =>
        {
            await Task.CompletedTask;

            var html = Read("ui/setup.html");
            var js = Code(Read("ui/setup.js"));

            var ids = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match match in Regex.Matches(html, @"id=""([a-z0-9-]+)"""))
            {
                ids.Add(match.Groups[1].Value);
            }

            var read = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match match in Regex.Matches(js, @"\$\('([a-z0-9-]+)'\)"))
            {
                read.Add(match.Groups[1].Value);
            }

            Assert.True(read.Count >= 20, $"Only {read.Count} element(s) were parsed; the scanner has drifted.");

            foreach (var id in read)
            {
                Assert.True(
                    ids.Contains(id),
                    $"setup.js reads [{id}] and setup.html has no element with that id. "
                    + "A box was renamed on one side only, and the setting it carries is silently dropped.");
            }

            // AND THE OTHER DIRECTION, for the fields: a box drawn and never
            // read is a question the person answers and the node never hears.
            foreach (Match match in Regex.Matches(js, @"\['([a-z0-9-]+)', '(HMS_[A-Z_]+)'\]"))
            {
                Assert.True(
                    ids.Contains(match.Groups[1].Value),
                    $"The field table maps [{match.Groups[1].Value}] to {match.Groups[2].Value}, "
                    + "and no such box exists.");
            }
        });

        tests.Add("console", "every URL the setup screen calls is a setup route", async () =>
        {
            await Task.CompletedTask;

            var table = SetupApi.Build(new SetupService(
                Path.Combine(Path.GetTempPath(), "hms-setup-routes.env"),
                problems: () => []));

            var js = Code(Read("ui/setup.js"));

            var calls = new List<(string Method, string Path)>();

            foreach (Match match in Regex.Matches(js, @"send\('(GET|POST)', '(/[^']+)'"))
            {
                calls.Add((match.Groups[1].Value, match.Groups[2].Value));
            }

            Assert.True(calls.Count >= 4, $"Only {calls.Count} call(s) were parsed; the scanner has drifted.");

            foreach (var (method, path) in calls)
            {
                Assert.True(
                    table.Match(method, path).Found,
                    $"The setup screen calls [{method} {path}] and no route matches it.");
            }

            // AND THE CLINICAL API IS NOT THERE AT ALL. Setup runs with no
            // database open, so a route that reached one would be answering from
            // a branch nobody has chosen yet.
            foreach (var path in new[] { "/api/hms/screens/patients", "/api/hms/auth/login", "/api/node/printers" })
            {
                Assert.False(
                    table.Match("GET", path).Found || table.Match("POST", path).Found,
                    $"The setup surface serves [{path}]. It must serve the form and nothing else.");
            }
        });

        /*
         * NOTHING IS REMEMBERED IN THE BROWSER, and this is the one screen where
         * that is a rule rather than a preference: the two things it handles —
         * a branch's sync key and an administrator's password — are the two
         * credentials this node is least entitled to keep. The console stores a
         * token and a colour; setup stores nothing.
         */
        tests.Add("console", "the setup screen keeps no secret in the browser", async () =>
        {
            await Task.CompletedTask;

            var js = Code(Read("ui/setup.js"));

            foreach (var store in new[] { "localStorage", "sessionStorage", "document.cookie", "indexedDB" })
            {
                Assert.False(
                    js.Contains(store, StringComparison.Ordinal),
                    $"setup.js uses {store}. This screen handles a branch key and an "
                    + "administrator's password; neither may outlive the request it was typed for.");
            }

            // THE PASSWORD IS DROPPED ONCE IT HAS BOUGHT THE LIST, in the script
            // itself, so a screen somebody walked away from is not holding one.
            Assert.Contains(js, "$('password').value = ''");
        });

        tests.Add("console", "the content policy forbids inline script and style", async () =>
        {
            await Task.CompletedTask;

            Assert.False(
                ConsoleUi.Policy.Contains("unsafe-inline", StringComparison.OrdinalIgnoreCase),
                "The console's content policy allows inline script or style. That is the usual "
                + "way a policy is 'fixed' when something stops working, and it removes most of "
                + "what the policy was for.");

            Assert.False(
                ConsoleUi.Policy.Contains("unsafe-eval", StringComparison.OrdinalIgnoreCase),
                "The console's content policy allows eval.");

            foreach (var directive in new[] { "default-src 'self'", "frame-ancestors 'none'" })
            {
                Assert.Contains(ConsoleUi.Policy, directive);
            }
        });

        /*
         * Patient names and complaints arrive from the cloud and from other
         * branches, so they are somebody else's input twice over. The console
         * puts every one of them in through textContent; `innerHTML` anywhere in
         * it would be a stored cross-site-scripting hole reachable by whoever can
         * register a patient at any branch of the hospital.
         */
        tests.Add("console", "the console never writes server data as markup", async () =>
        {
            await Task.CompletedTask;

            var script = Code(Read("ui/console.js"));

            foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write" })
            {
                Assert.False(
                    script.Contains(sink, StringComparison.Ordinal),
                    $"The console script uses [{sink}]. Every value it shows comes from the cloud "
                    + "or another branch; it must reach the page through textContent.");
            }

            // An inline handler in the markup would also be blocked by the
            // content policy, which would be discovered as "the button does
            // nothing" rather than as a policy violation.
            var html = Code(Read("ui/index.html"));

            Assert.False(
                Regex.IsMatch(html, @"(?i)\son[a-z]+\s*="),
                "The console markup carries an inline event handler, which its own "
                + "content policy forbids — the control would silently do nothing.");
        });
    }

    /// <summary>
    /// The asset with its comments removed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// BECAUSE A GUARD THAT READS PROSE CAN BE SATISFIED BY REWORDING IT. The
    /// first run of the markup test below failed on this console's own header
    /// comment, which explains that it never uses <c>innerHTML</c> — the comment
    /// said the word, so the check fired. Had that been "fixed" by rewriting the
    /// comment, the test would have gone green while checking nothing.
    /// </para>
    /// <para>
    /// A LINE COMMENT IS ONLY STRIPPED WHEN IT STARTS THE LINE. Cutting from any
    /// <c>//</c> would also cut from one inside a string, and everything after it
    /// on that line with it — which, in a check for a forbidden call, is a false
    /// NEGATIVE. Erring the other way merely risks a false alarm, and somebody
    /// reads a false alarm.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The braces-balanced body that follows the first mention of <paramref name="anchor"/>.
    /// </summary>
    /// <remarks>
    /// A SCAN AND NOT A REGEX, for the reason the api() scanner below gives: a
    /// pattern that stopped at the first <c>}</c> would read half of a handler
    /// and pass a test on the half it never saw.
    /// </remarks>
    private static string Block(string js, string anchor)
    {
        var at = js.IndexOf(anchor, StringComparison.Ordinal);

        Assert.True(at >= 0, $"the console no longer has a '{anchor}'.");

        var open = js.IndexOf('{', at);

        Assert.True(open >= 0, $"'{anchor}' is not followed by a block.");

        var depth = 0;

        for (var i = open; i < js.Length; i++)
        {
            if (js[i] == '{') { depth++; }
            else if (js[i] == '}' && --depth == 0) { return js[open..(i + 1)]; }
        }

        Assert.Fail($"'{anchor}' has an unbalanced block.");

        return "";
    }

    private static string Code(string text)
    {
        var stripped = Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        stripped = Regex.Replace(stripped, @"<!--.*?-->", " ", RegexOptions.Singleline);
        stripped = Regex.Replace(stripped, @"(?m)^\s*//.*$", " ");

        return stripped;
    }

    /// <summary>
    /// Every <c>api('METHOD', …)</c> call in the script, as a method and a probe path.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A SCANNER AND NOT A REGEX, and the first version of this test is why. The
    /// script builds a path by concatenation — <c>'/vitals/' + id + '/void'</c> —
    /// and a regex that took only the leading literal produced
    /// <c>/api/hms/vitals/{uuid}</c>, missing the <c>/void</c> that the route
    /// actually has. It failed a correct call, which is the kind of false alarm
    /// that gets a test deleted.
    /// </para>
    /// <para>
    /// So the whole argument is read to its closing bracket, the QUOTED pieces
    /// are kept in order, and each gap between them — whatever expression it
    /// was — becomes a uuid, which is what every id in this API is. A query
    /// string is dropped: the matcher takes a path.
    /// </para>
    /// </remarks>
    private static List<(string Method, string Path)> ApiCalls(string js)
    {
        const string Uuid = "00000000-0000-0000-0000-000000000000";
        var calls = new List<(string, string)>();

        // TWO HELPERS, TWO BASES, AND BOTH HAVE TO BE SCANNED. The console calls
        // api() for the hospital's data under /api/hms and nodeApi() for this
        // computer's own endpoints under /api/node — the split is the schema's,
        // since a printer never synchronises. A scanner that knew only the first
        // would silently stop covering every printer route.
        foreach (Match head in Regex.Matches(js, @"\b(api|nodeApi)\(\s*'([A-Z]+)'\s*,\s*"))
        {
            var at = head.Index + head.Length;
            var depth = 0;
            var quote = '\0';
            var parts = new List<string>();
            var literal = new StringBuilder();

            // A GAP IS PER-GAP, NOT PER-CALL. The first version of this kept one
            // flag for the whole argument and joined the literals with it as a
            // separator — so '/patients/' + id, which has exactly ONE literal,
            // got no separator at all and probed /api/hms/patients/ with the id
            // missing. A single-literal path with a trailing expression is the
            // commonest shape in this file.
            var pending = false;

            for (; at < js.Length; at++)
            {
                var c = js[at];

                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';

                        if (pending && parts.Count > 0) { parts.Add(Uuid); }

                        parts.Add(literal.ToString());
                        literal.Clear();
                        pending = false;
                    }
                    else
                    {
                        literal.Append(c);
                    }

                    continue;
                }

                if (c is '\'' or '"')
                {
                    quote = c;
                    continue;
                }

                if (c is '(' or '[' or '{')
                {
                    depth++;
                    pending = true;
                    continue;
                }

                if (c is ')' or ']' or '}')
                {
                    // The call's own closing bracket: the argument list ends.
                    if (depth == 0) { break; }

                    depth--;
                    pending = true;
                    continue;
                }

                // A comma at depth 0 ends the path argument; the body follows.
                if (c == ',' && depth == 0) { break; }

                if (!char.IsWhiteSpace(c) && c != '+') { pending = true; }
            }

            if (parts.Count == 0) { continue; }

            // A TRAILING EXPRESSION IS AN ID TOO: '/patients/' + id ends with a
            // gap and no literal after it.
            if (pending) { parts.Add(Uuid); }

            var path = string.Concat(parts).Split('?')[0];

            if (!path.StartsWith('/')) { continue; }

            var root = head.Groups[1].Value == "nodeApi" ? "/api/node" : "/api/hms";

            calls.Add((head.Groups[2].Value, root + path));
        }

        return calls;
    }

    private static string Read(string name)
    {
        var assembly = typeof(ConsoleUi).Assembly;

        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new AssertionFailedException(
                $"The console asset [{name}] is not embedded in {assembly.GetName().Name}. "
                + "Check the EmbeddedResource entries in Hospital.Node.csproj.");

        using var reader = new StreamReader(stream, Encoding.UTF8);

        return reader.ReadToEnd();
    }
}
