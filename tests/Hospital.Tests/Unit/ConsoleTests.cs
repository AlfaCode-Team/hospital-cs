using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.Json;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Node;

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
