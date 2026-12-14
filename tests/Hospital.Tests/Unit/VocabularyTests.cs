using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Hospital.Clinical.Domain;
using Hospital.Data.Policy;

namespace Hospital.Tests.Unit;

/// <summary>
/// The strings this node shares with the PHP cloud, pinned.
/// </summary>
/// <remarks>
/// <para>
/// WHY THIS FILE EXISTS. <c>hms_visits</c> is a SYNCED table, so its
/// <c>status</c> and <c>type</c> columns are a wire format shared with
/// <c>hkm-plugin-hospital</c> — and for a while they did not match it. This node
/// used <c>triage / consultation / laboratory / pharmacy / billing</c> and
/// <c>outpatient / emergency / followup / antenatal</c>; the cloud used ten
/// <c>waiting_*</c>-style statuses and three types, overlapping in
/// <c>registered</c> and <c>closed</c> alone. Nothing caught it: both sides
/// compiled, both sides' tests passed, and the stub cloud used in the exchange
/// tests echoes rows back without parsing them. The first real push would have
/// thrown <c>DomainException: Unknown visit status "triage"</c> on the cloud,
/// and the first real pull would have dropped every arriving visit out of every
/// queue on this node.
/// </para>
/// <para>
/// HOW IT IS PINNED — TWICE, on purpose. The literals below are the contract and
/// always run. On top of that, when the plugin checkout can be found on this
/// machine, its PHP enums are PARSED and compared, so a change made on the cloud
/// side turns this red here rather than at a hospital. The literal half is what
/// makes the test meaningful in CI, where the plugin is not checked out; the
/// parsed half is what makes it notice a change nobody told us about.
/// </para>
/// <para>
/// A test that merely restated <c>VisitStatus.All</c> back to itself would have
/// passed before the fix and after it. The point is the comparison with the
/// OTHER system.
/// </para>
/// </remarks>
public static class VocabularyTests
{
    /// <summary>Where the cloud plugin sits, relative to this repository.</summary>
    private const string PluginRelative = "../../PLUGINS/PHP/hkm-plugin-hospital";

    public static void Register(TestRegistry tests)
    {
        tests.Add("vocabulary", "the visit statuses are the cloud's ten, in order", async () =>
        {
            string[] expected =
            [
                "registered", "waiting_triage", "waiting_doctor", "in_consultation",
                "waiting_lab", "lab_done", "waiting_payment", "waiting_pharmacy",
                "closed", "cancelled",
            ];

            Assert.Equal(
                string.Join(",", expected),
                string.Join(",", VisitStatus.All),
                "VisitStatus.All must be the cloud's enum, verbatim.");

            // The two the old vocabulary got wrong by LOOKING right.
            Assert.False(VisitStatus.Exists("triage"), "\"triage\" is not a status; \"waiting_triage\" is.");
            Assert.False(VisitStatus.Exists("consultation"));
            Assert.False(VisitStatus.Exists("laboratory"));
            Assert.False(VisitStatus.Exists("billing"));

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "the visit types are the cloud's three", async () =>
        {
            Assert.Equal("walk_in,opd,ipd", string.Join(",", VisitType.All));

            Assert.False(VisitType.Exists("outpatient"), "\"outpatient\" is the LABEL; the value is \"opd\".");
            Assert.False(VisitType.Exists("emergency"));
            Assert.False(VisitType.Exists("antenatal"));

            Assert.Equal("Walk-in", VisitType.Label("walk_in"));
            Assert.Equal("Outpatient", VisitType.Label("opd"));
            Assert.Equal("Inpatient", VisitType.Label("ipd"));

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "labels are built the cloud's way", async () =>
        {
            // ucfirst(str_replace('_', ' ', $value)) — so a screen that shows a
            // status shows the same words on both sides of the sync.
            Assert.Equal("Waiting triage", VisitStatus.Label("waiting_triage"));
            Assert.Equal("In consultation", VisitStatus.Label("in_consultation"));
            Assert.Equal("Lab done", VisitStatus.Label("lab_done"));
            Assert.Equal("Closed", VisitStatus.Label("closed"));

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "the short queue names resolve the way the cloud resolves them", async () =>
        {
            Assert.Equal("waiting_triage", VisitStatus.ForQueue("triage"));
            Assert.Equal("waiting_doctor", VisitStatus.ForQueue("doctor"));
            Assert.Equal("waiting_lab", VisitStatus.ForQueue("lab"));
            Assert.Equal("waiting_payment", VisitStatus.ForQueue("payment"));
            Assert.Equal("waiting_pharmacy", VisitStatus.ForQueue("pharmacy"));
            Assert.Null(VisitStatus.ForQueue("consultation"));

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "the roles are the cloud's thirteen, in order", async () =>
        {
            // SRS 3.1's eight, then the five the December 2026 departments
            // brought. Appended rather than interleaved, because the ORDER is
            // compared against the PHP file column by column.
            Assert.Equal(
                "owner,admin,cashier,triage,nurse,doctor,lab,pharmacy,"
                + "radiographer,midwife,theatre,bloodbank,records",
                string.Join(",", Role.All));

            Assert.True(Role.IsAdministrative("owner"));
            Assert.True(Role.IsAdministrative("admin"));
            Assert.False(Role.IsAdministrative("cashier"));

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "the cloud's own enums still say the same thing", async () =>
        {
            var plugin = FindPlugin();

            if (plugin is null)
            {
                // NOT A PASS AND NOT A FAILURE DRESSED AS ONE. The literals above
                // have already run; this case can only add information when the
                // other repository is present, and saying so is better than
                // asserting something it did not check.
                Console.WriteLine(
                    "      (the plugin checkout was not found, so the cloud's files were not read; "
                    + "the pinned literals above still ran)");

                return;
            }

            var statuses = EnumValues(Path.Combine(plugin, "Domain/ValueObjects/VisitStatus.php"));
            var types = EnumValues(Path.Combine(plugin, "Domain/ValueObjects/VisitType.php"));
            var roles = EnumValues(Path.Combine(plugin, "Domain/ValueObjects/Role.php"));

            Assert.Equal(
                string.Join(",", statuses),
                string.Join(",", VisitStatus.All),
                "VisitStatus.php has changed. hms_visits.status is a synced column — "
                + "a value only one side knows is a DomainException on the cloud or an "
                + "invisible visit here.");

            Assert.Equal(string.Join(",", types), string.Join(",", VisitType.All), "VisitType.php has changed.");
            Assert.Equal(string.Join(",", roles), string.Join(",", Role.All), "Role.php has changed.");

            // THE TRANSITION TABLE TOO, because a status both sides know is not
            // enough: if the cloud allows waiting_payment → closed and this node
            // does not, a cashier closes a visit on the web and cannot close the
            // same visit here.
            var onward = OnwardTable(Path.Combine(plugin, "Domain/Services/VisitTransition.php"));

            Assert.True(onward.Count > 0, "No ONWARD table was parsed out of VisitTransition.php.");

            foreach (var (from, to) in onward)
            {
                Assert.Equal(
                    string.Join(",", to),
                    string.Join(",", VisitStatus.NextFrom(from)),
                    $"The onward moves from \"{from}\" differ from VisitTransition.php.");
            }

            Assert.Equal(
                onward.Count,
                VisitStatus.All.Count,
                "VisitTransition.php names a different number of statuses than VisitStatus.All.");

            await Task.CompletedTask;
        });

        tests.Add("vocabulary", "the console speaks the same statuses as the node", async () =>
        {
            // THE THIRD COPY, and the one nothing was watching. console.js holds
            // its own QUEUE_ORDER (the tiles' reading order is a layout decision,
            // so it is a list and not derived at runtime) and its own LABELS. Both
            // drifted with the rest, and the browser walkthrough did not notice:
            // an unknown status is appended rather than dropped, so a stale list
            // renders a plausible dashboard with the tiles in the wrong order and
            // nothing in red.
            var script = Script();

            var order = ListIn(script, "QUEUE_ORDER");

            Assert.Equal(
                string.Join(",", VisitStatus.All),
                string.Join(",", order),
                "console.js QUEUE_ORDER has drifted from VisitStatus.All.");

            // A label AND a phrase for every one of them, so nothing falls
            // through to a raw database value or to "sent to with doctor". Both
            // maps are keyed by status, so both drift the same way.
            foreach (var status in VisitStatus.All)
            {
                Assert.Equal(
                    2,
                    Regex.Matches(script, @"(?m)^\s*" + Regex.Escape(status) + @"\s*:\s*'[^']+'").Count,
                    $"console.js should have exactly one LABELS and one MOVED entry for \"{status}\".");
            }

            // The visit-type <select> is the other place a synced value is typed
            // out by hand, and a wrong option there is a row the cloud refuses.
            //
            // SCOPED TO THAT ONE SELECT, not the whole document. A first version
            // searched the markup for a bare value="emergency" and went red on
            // the TRIAGE CATEGORY, which is a different closed vocabulary that
            // happens to share a word — the kind of false positive that gets a
            // guard deleted rather than fixed.
            // THE SET, NOT THE ORDER. Which option a dropdown lists first is a
            // UI decision — the commonest visit type leads, so a receptionist
            // does not open the menu forty times a morning — while VisitType.All
            // is the cloud's declaration order. Pinning the order here would
            // force one of those two to be wrong.
            SameSet(VisitType.All, OptionsOf(Markup(), "visitType"), "the visit type");

            // The triage vocabularies, each in its own select. Their leading
            // empty value is "not recorded", which is a real answer at triage
            // and distinct from every value in the vocabulary.
            SameSet(TriageVocabulary.Category, OptionsOf(Markup(), "v-triageCategory"), "urgency");
            SameSet(TriageVocabulary.Oedema, OptionsOf(Markup(), "v-oedema"), "oedema");
            SameSet(TriageVocabulary.NutritionStatus, OptionsOf(Markup(), "v-nutritionStatus"), "nutrition");

            await Task.CompletedTask;
        });
    }

    /// <summary>
    /// The same values, whatever order they are listed in.
    /// </summary>
    /// <remarks>
    /// An empty option value is DROPPED before comparing: it means "not
    /// recorded", which every one of these selects offers and no vocabulary
    /// contains.
    /// </remarks>
    private static void SameSet(IReadOnlyList<string> expected, List<string> offered, string what)
    {
        var listed = offered.Where(v => v.Length > 0).OrderBy(v => v, StringComparer.Ordinal).ToList();
        var wanted = expected.OrderBy(v => v, StringComparer.Ordinal).ToList();

        Assert.Equal(
            string.Join(",", wanted),
            string.Join(",", listed),
            $"The {what} <select> offers a different set of values than the node accepts.");
    }

    /// <summary>
    /// The <c>value</c> of every option in one <c>select</c>, in document order.
    /// </summary>
    /// <remarks>
    /// IT MUST FIND THE SELECT OR FAIL. A regex that matched nothing would
    /// compare an empty list with an empty list on a renamed id and pass.
    /// </remarks>
    private static List<string> OptionsOf(string markup, string id)
    {
        var start = markup.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);

        Assert.True(start >= 0, $"The markup has no element with id \"{id}\".");

        var end = markup.IndexOf("</select>", start, StringComparison.Ordinal);

        Assert.True(end > start, $"The <select> with id \"{id}\" is not closed.");

        var values = Regex.Matches(markup[start..end], @"<option\s+value=""([^""]*)""")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.True(values.Count > 0, $"No options were parsed out of \"{id}\".");

        return values;
    }

    /// <summary>The console script, as the node serves it.</summary>
    private static string Script() => Embedded("ui/console.js");

    /// <summary>The console markup, as the node serves it.</summary>
    private static string Markup() => Embedded("ui/index.html");

    private static string Embedded(string name)
    {
        var assembly = typeof(Hospital.Node.ConsoleUi).Assembly;

        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new AssertionFailedException($"The console asset [{name}] is not embedded.");

        using var reader = new StreamReader(stream, Encoding.UTF8);

        return reader.ReadToEnd();
    }

    /// <summary>
    /// The string members of a <c>var NAME = [...]</c> array in the script.
    /// </summary>
    /// <remarks>
    /// IT MUST FIND THE ARRAY OR FAIL, never return an empty list: a parser that
    /// quietly matched nothing would compare "" with "" and pass, which is the
    /// exact failure this whole file exists to rule out.
    /// </remarks>
    private static List<string> ListIn(string script, string name)
    {
        var match = Regex.Match(script, @"var\s+" + Regex.Escape(name) + @"\s*=\s*\[(.*?)\]", RegexOptions.Singleline);

        Assert.True(match.Success, $"console.js no longer declares {name} as an array literal.");

        var members = Regex.Matches(match.Groups[1].Value, @"'([a-z_]+)'")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.True(members.Count > 0, $"No members were parsed out of {name}.");

        return members;
    }

    /// <summary>
    /// The plugin checkout, if this machine has one.
    /// </summary>
    /// <remarks>
    /// WALKS UP FROM THE BINARY rather than trusting a working directory: the
    /// test runner is started from several places (the solution root, the test
    /// project, an IDE) and a relative path that works in one fails in another —
    /// silently, by finding nothing and skipping.
    /// </remarks>
    private static string? FindPlugin()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);

        while (at is not null)
        {
            var candidate = Path.GetFullPath(Path.Combine(at.FullName, PluginRelative));

            if (File.Exists(Path.Combine(candidate, "Domain/ValueObjects/VisitStatus.php")))
            {
                return candidate;
            }

            at = at.Parent;
        }

        return null;
    }

    /// <summary>The backed values of a PHP enum, in declaration order.</summary>
    private static List<string> EnumValues(string path)
    {
        if (!File.Exists(path))
        {
            Assert.Fail($"Expected the cloud's enum at {path}, which is not there.");
        }

        var text = File.ReadAllText(path);
        var values = new List<string>();

        // `case Registered = 'registered';` — the only form these files use, and
        // asserting that rather than writing a tolerant parser is deliberate: a
        // parser that silently matched nothing would make this test green.
        foreach (Match match in Regex.Matches(text, @"case\s+\w+\s*=\s*'([a-z_]+)'\s*;"))
        {
            values.Add(match.Groups[1].Value);
        }

        Assert.True(values.Count > 0, $"No enum cases were parsed out of {path}.");

        return values;
    }

    /// <summary>
    /// The ONWARD table out of VisitTransition.php.
    /// </summary>
    /// <remarks>
    /// A LINE AT A TIME, between the <c>const array ONWARD = [</c> and its
    /// closing <c>];</c>. Each line is <c>'from' => ['a', 'b'],</c> — or an empty
    /// list for a final status, which must be read as "no moves" and not skipped.
    /// </remarks>
    private static List<(string From, List<string> To)> OnwardTable(string path)
    {
        if (!File.Exists(path))
        {
            Assert.Fail($"Expected the cloud's transition table at {path}, which is not there.");
        }

        var text = File.ReadAllText(path);
        var open = text.IndexOf("ONWARD = [", StringComparison.Ordinal);

        Assert.True(open >= 0, "VisitTransition.php no longer declares ONWARD.");

        var close = text.IndexOf("];", open, StringComparison.Ordinal);

        Assert.True(close > open, "The ONWARD table in VisitTransition.php is not closed.");

        var body = text[(open + "ONWARD = [".Length)..close];
        var table = new List<(string, List<string>)>();

        foreach (Match row in Regex.Matches(body, @"'([a-z_]+)'\s*=>\s*\[([^\]]*)\]"))
        {
            table.Add((
                row.Groups[1].Value,
                Regex.Matches(row.Groups[2].Value, @"'([a-z_]+)'")
                    .Select(m => m.Groups[1].Value)
                    .ToList()));
        }

        return table;
    }
}
