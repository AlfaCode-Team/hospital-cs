using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Tests.Unit;

/// <summary>
/// SRS 3.2, and whether this node still says what the cloud says.
/// </summary>
/// <remarks>
/// <para>
/// THE MATRIX IS A SYNCED VOCABULARY, exactly like the visit statuses, and it
/// fails more quietly than they do. A status both sides do not share throws; a
/// PERMISSION both sides do not share just lets somebody through on one side and
/// refuses them on the other — and the side that lets them through is the one
/// nobody files a bug about.
/// </para>
/// <para>
/// TWO LAYERS, FOR THE SAME REASON <see cref="VocabularyTests"/> HAS TWO. The
/// pinned assertions below always run, including in CI where the PHP plugin is
/// not checked out; the cross-parse runs on a machine that has both and is the
/// one that catches a cell edited on the cloud. A test that could only run with
/// both repositories present would be a test that never ran.
/// </para>
/// </remarks>
public static class PermissionTests
{
    /// <summary>Where the cloud plugin sits, relative to this repository.</summary>
    private const string PluginRelative = "../../PLUGINS/PHP/hkm-plugin-hospital";

    private const string MatrixPath = "Domain/Services/PermissionMatrix.php";

    public static void Register(TestRegistry tests)
    {
        tests.Add("permissions", "every row of the matrix is complete and parses", async () =>
        {
            await Task.CompletedTask;

            Assert.Equal(28, PermissionMatrix.Modules.Count, "A module was added to or removed from the matrix.");

            foreach (var module in PermissionMatrix.Modules)
            {
                foreach (var role in Role.All)
                {
                    // THE CALL ITSELF IS THE ASSERTION: AccessLevel.Parse throws
                    // on an unknown letter, so a typo'd cell ("X") fails here
                    // rather than silently denying one role one module.
                    var grant = PermissionMatrix.ForRole(role, module);

                    Assert.True(
                        grant.Denied || AccessLevel.Rank(grant.Level) > 0,
                        $"{role}/{module} parsed to a level with no rank.");
                }
            }

            // A MODULE NOT IN THE TABLE DENIES EVERYBODY — the direction the
            // cloud's own comment argues for. The opposite default ships a
            // forgotten feature to the whole hospital.
            Assert.True(PermissionMatrix.ForRole(Role.Owner, "teleporter").Denied);
            Assert.False(PermissionMatrix.Exists("teleporter"));
        });

        tests.Add("permissions", "the cells this node depends on are the printed ones", async () =>
        {
            await Task.CompletedTask;

            // THE FOUR THIS NODE ACTUALLY ENFORCES TODAY, written out so that
            // changing one is a visible edit to a test and not a side effect.
            // A doctor reads a patient and does not create one:
            Assert.True(PermissionMatrix.Allows([Role.Doctor], "patients", AccessLevel.View));
            Assert.False(PermissionMatrix.Allows([Role.Doctor], "patients", AccessLevel.Create));

            // Reception creates and corrects — and stops there. 'A' on this row
            // is the undo half (merge, privacy, taking an allergy off a record)
            // and it belongs to the records office, as on the cloud.
            Assert.True(PermissionMatrix.Allows([Role.Cashier], "patients", AccessLevel.Create));
            Assert.False(PermissionMatrix.Allows([Role.Cashier], "patients", AccessLevel.All));
            Assert.True(PermissionMatrix.Allows([Role.Records], "patients", AccessLevel.All));

            // A nurse opens a visit; only reception and the administrator take
            // one back:
            Assert.True(PermissionMatrix.Allows([Role.Nurse], "visits", AccessLevel.Create));
            Assert.False(PermissionMatrix.Allows([Role.Nurse], "visits", AccessLevel.All));

            // Triage fills the chart in; the doctor reads it:
            Assert.True(PermissionMatrix.Allows([Role.Triage], "vitals", AccessLevel.All));
            Assert.True(PermissionMatrix.Allows([Role.Doctor], "vitals", AccessLevel.View));
            Assert.False(PermissionMatrix.Allows([Role.Doctor], "vitals", AccessLevel.Create));

            // And the lab is not in the vitals row at all:
            Assert.True(PermissionMatrix.ForRole(Role.Lab, "vitals").Denied);
        });

        tests.Add("permissions", "holding two roles widens, never narrows", async () =>
        {
            await Task.CompletedTask;

            // SRS 3.1: "One person can hold more than one role". A doctor who is
            // also on triage may fill the chart in; neither role alone loses
            // anything by the other being there.
            Assert.True(PermissionMatrix.Allows([Role.Doctor, Role.Triage], "vitals", AccessLevel.All));
            Assert.True(PermissionMatrix.Allows([Role.Triage, Role.Doctor], "vitals", AccessLevel.All));

            Assert.True(
                PermissionMatrix.Allows([Role.Lab, Role.Doctor], "vitals", AccessLevel.View),
                "A role with no cell at all must not cancel out a role that has one.");

            Assert.Equal(
                AccessLevel.None,
                PermissionMatrix.ForRoles([], "patients").Level,
                "No roles at all must grant nothing.");

            Assert.Equal(
                AccessLevel.None,
                PermissionMatrix.ForRoles(null, "patients").Level);
        });

        tests.Add("permissions", "a blank cell is not satisfied by asking for nothing", async () =>
        {
            await Task.CompletedTask;

            // THE HOLE THIS CLOSES IS A CARELESS CALLER'S DEFAULT. Require(module)
            // with no level would ask for AccessLevel.None, and a rank comparison
            // alone would answer yes for a role whose cell is blank.
            Assert.False(PermissionMatrix.Allows([Role.Lab], "vitals", AccessLevel.None));
            Assert.False(PermissionMatrix.Allows([Role.Doctor], "billing", AccessLevel.None));
            Assert.False(Grant.None.Allows(AccessLevel.None));
        });

        tests.Add("permissions", "the scope cells are the two written in words", async () =>
        {
            await Task.CompletedTask;

            // The printed matrix writes a letter in every cell but two, where it
            // writes a phrase instead: a cashier's and a pharmacist's reports are
            // their own shift's, and an admin's administration is their branch's.
            Assert.Equal(Scope.OwnShift, PermissionMatrix.ForRole(Role.Cashier, "reports").Scope);
            Assert.Equal(Scope.OwnShift, PermissionMatrix.ForRole(Role.Pharmacy, "reports").Scope);
            Assert.Equal(Scope.Branch, PermissionMatrix.ForRole(Role.Admin, "admin").Scope);

            // The owner is the one role that sees past its own branch, which is
            // what makes a group of hospitals one business.
            Assert.Equal(Scope.Global, PermissionMatrix.ForRole(Role.Owner, "reports").Scope);
            Assert.Equal(Scope.Branch, PermissionMatrix.ForRole(Role.Nurse, "vitals").Scope);
        });

        tests.Add("permissions", "a guest is refused and the node itself is not", async () =>
        {
            await Task.CompletedTask;

            var guest = Permit.For(Caller.Guest.Roles, null);

            Assert.False(guest.May("patients", AccessLevel.View));
            Assert.False(guest.May("admin", AccessLevel.View));

            // THE ONE CALLER ALLOWED EVERYTHING IS THE NODE, and it is a named
            // thing rather than the absence of an identity. "No identity" must
            // never mean "permitted" — that is the shape the hole always takes.
            Assert.True(Permit.AsSystem().May("admin", AccessLevel.All));
            Assert.True(Permit.AsSystem().May("vitals", AccessLevel.All));

            var refused = false;

            try
            {
                guest.Require("patients", AccessLevel.View);
            }
            catch (AlfacodeTeam.ServicePlatform.Exceptions.ServiceException exception)
            {
                refused = true;

                Assert.Equal("access.not_permitted", exception.Code);
                Assert.Equal(
                    AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Forbidden,
                    exception.Status,
                    "A refusal served as a 500 tells the console nothing it can act on.");
            }

            Assert.True(refused, "A guest was not refused.");
        });

        tests.Add("permissions", "a temporary grant widens one module and nothing else", async () =>
        {
            await Task.CompletedTask;

            // SRS 3.4. A lent grant is the reason the matrix is not the last
            // word; it must widen the module it names and leave every other one
            // where the role left it.
            var lent = new Dictionary<string, Grant>(StringComparer.Ordinal)
            {
                ["billing"] = Grant.Of(AccessLevel.All),
            };

            var permit = Permit.For([Role.Doctor], lent);

            Assert.True(permit.May("billing", AccessLevel.All), "The lent grant did not apply.");
            Assert.False(permit.May("accounting", AccessLevel.View), "The lent grant leaked.");
            Assert.True(permit.May("vitals", AccessLevel.View), "The role's own cells were lost.");

            // AND NEVER NARROWS. A grant of View on a module the role already
            // holds All on must not take All away — a grant is a loan, not a
            // reassignment.
            var narrowing = new Dictionary<string, Grant>(StringComparer.Ordinal)
            {
                ["consultations"] = Grant.Of(AccessLevel.View),
            };

            Assert.True(
                Permit.For([Role.Doctor], narrowing).May("consultations", AccessLevel.All),
                "A View grant narrowed a role that already held All.");
        });

        tests.Add("permissions", "the cloud's matrix still says the same thing", async () =>
        {
            await Task.CompletedTask;

            var plugin = FindPlugin();

            if (plugin is null)
            {
                Console.WriteLine(
                    "      (the plugin checkout was not found, so PermissionMatrix.php was not read; "
                    + "the pinned cells above still ran)");

                return;
            }

            var cloud = CloudMatrix(Path.Combine(plugin, MatrixPath));

            Assert.Equal(
                string.Join(",", cloud.Keys),
                string.Join(",", PermissionMatrix.Modules),
                "PermissionMatrix.php has a different set of modules, in a different order.");

            foreach (var (module, row) in cloud)
            {
                foreach (var (role, letter) in row)
                {
                    Assert.Equal(
                        AccessLevel.Parse(letter),
                        PermissionMatrix.ForRole(role, module).Level,
                        $"The cell [{module}][{role}] is \"{letter}\" on the cloud and "
                        + $"\"{PermissionMatrix.ForRole(role, module).Level}\" here. "
                        + "One side is letting somebody in that the other refuses.");
                }
            }

            // THE SCOPES TOO, because a cashier whose reports are their own
            // shift's on the cloud and their branch's here is reading other
            // people's tills — a cell written in words, and therefore the cell
            // most easily dropped in a transcription.
            foreach (var (module, row) in CloudScopes(Path.Combine(plugin, MatrixPath)))
            {
                foreach (var (role, scope) in row)
                {
                    Assert.Equal(
                        scope,
                        PermissionMatrix.ForRole(role, module).Scope,
                        $"The scope of [{module}][{role}] differs from PermissionMatrix.php.");
                }
            }
        });
    }

    /// <summary>
    /// The MATRIX constant out of PermissionMatrix.php.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A ROW AT A TIME, NOT A LINE AT A TIME, and every row must parse. Each is
    /// <c>'module' => ['owner' => 'V', …],</c> — so the module name comes off the
    /// front and the cells off the rest. A tolerant parser that skipped what it
    /// did not understand would make this test green by reading nothing, which is
    /// the one outcome worse than it failing.
    /// </para>
    /// <para>
    /// IT USED TO SPLIT ON NEWLINES, AND THAT IS EXACTLY HOW IT BROKE. When the
    /// cloud grew from eight roles to thirteen, each row stopped fitting on one
    /// line and became three. Every row then parsed to ZERO cells and the test
    /// failed with "the patients row has 0 cells, not 8" — which reads like a
    /// drift in the table and was really this parser not finding it. The guard
    /// that was meant to catch a changed cell had stopped being able to READ the
    /// table, so nothing was comparing the cells either. Hence
    /// <see cref="CloudRows"/>: bracket depth, not line endings.
    /// </para>
    /// </remarks>
    private static Dictionary<string, Dictionary<string, string>> CloudMatrix(string path)
    {
        var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var (module, inner) in CloudRows(path, "MATRIX = ["))
        {
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (Match cell in Regex.Matches(inner, @"'([a-z]+)'\s*=>\s*'([ACV]?)'"))
            {
                cells[cell.Groups[1].Value] = cell.Groups[2].Value;
            }

            Assert.Equal(
                Role.All.Count,
                cells.Count,
                $"The \"{module}\" row of PermissionMatrix.php has {cells.Count} cells, "
                + $"not {Role.All.Count}.");

            table[module] = cells;
        }

        Assert.True(table.Count > 0, "No MATRIX rows were parsed out of PermissionMatrix.php.");

        return table;
    }

    /// <summary>
    /// The <c>'key' => [ … ]</c> rows of a named PHP array, each as its inner text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// COMMENTS COME OUT FIRST, because the PHP file explains itself at length
    /// and those sentences contain both apostrophes and the word <c>=&gt;</c>.
    /// Leaving them in would have the cell regex reading prose.
    /// </para>
    /// <para>
    /// THEN BRACKET DEPTH, which is what makes this indifferent to how the rows
    /// are wrapped: a row is whatever sits between the <c>[</c> that follows a
    /// key and the <c>]</c> that closes it, however many newlines are in
    /// between. Rows are returned in file order, which is what lets the caller
    /// compare the ORDER of the modules and not merely the set.
    /// </para>
    /// </remarks>
    /// <summary>One line of PHP with any <c>//</c> comment taken off the end.</summary>
    /// <remarks>
    /// QUOTE-AWARE, because a cut at the first <c>//</c> would also cut a value
    /// containing one. Nothing in this file does today; a reader that is wrong
    /// only for inputs nobody has written yet is a reader that fails on the day
    /// somebody writes one.
    /// </remarks>
    private static string WithoutComment(string line)
    {
        var quoted = false;

        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
            {
                return line[..i];
            }
        }

        return line;
    }

    private static List<(string Key, string Inner)> CloudRows(string path, string opening)
    {
        var body = Between(path, opening);
        var stripped = new StringBuilder();

        foreach (var line in body.Split('\n'))
        {
            // A TRAILING COMMENT COUNTS TOO, not just a whole commented line.
            // SCOPES ends one of its rows with `], // "branch only"`, and that
            // comment is the only thing standing between this reader and the
            // closing bracket it is looking for.
            var text = WithoutComment(line).Trim();

            if (text.Length == 0)
            {
                continue;
            }

            stripped.Append(text).Append('\n');
        }

        var source = stripped.ToString();
        var rows = new List<(string, string)>();
        var at = 0;

        while (at < source.Length)
        {
            var head = Regex.Match(source[at..], @"'([a-z_0-9]+)'\s*=>\s*\[");

            if (!head.Success)
            {
                // Nothing but the last row's trailing comma and whitespace may
                // follow. Anything else is a shape this parser does not
                // understand, and silence about it is the failure mode this
                // method exists to avoid.
                var tail = source[at..].Trim().Trim(',').Trim();

                Assert.True(
                    tail.Length == 0,
                    $"{opening} in PermissionMatrix.php has text no row could be read from: " + tail);

                break;
            }

            var open = at + head.Index + head.Length - 1;
            var depth = 0;
            var close = -1;

            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '[')
                {
                    depth++;
                }
                else if (source[i] == ']')
                {
                    depth--;

                    if (depth == 0)
                    {
                        close = i;
                        break;
                    }
                }
            }

            Assert.True(close > open, $"The \"{head.Groups[1].Value}\" row of {opening} is not closed.");

            rows.Add((head.Groups[1].Value, source[(open + 1)..close]));
            at = close + 1;
        }

        return rows;
    }

    /// <summary>The SCOPES constant, whose values are PHP enum cases rather than strings.</summary>
    private static Dictionary<string, Dictionary<string, string>> CloudScopes(string path)
    {
        var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        // The same reader as the matrix. These rows still fit on one line today,
        // and that is not a property worth depending on twice.
        foreach (var (module, inner) in CloudRows(path, "SCOPES = ["))
        {
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (Match cell in Regex.Matches(inner, @"'([a-z]+)'\s*=>\s*Scope::(\w+)"))
            {
                cells[cell.Groups[1].Value] = cell.Groups[2].Value switch
                {
                    "OwnShift" => Scope.OwnShift,
                    "Branch" => Scope.Branch,
                    "Global" => Scope.Global,
                    var other => throw new InvalidOperationException($"Unknown Scope::{other}."),
                };
            }

            Assert.True(cells.Count > 0, $"The \"{module}\" SCOPES row parsed to nothing.");

            table[module] = cells;
        }

        Assert.True(table.Count > 0, "No SCOPES rows were parsed out of PermissionMatrix.php.");

        return table;
    }

    /// <summary>The text between a named PHP array's opening and its closing <c>];</c>.</summary>
    private static string Between(string path, string opening)
    {
        if (!File.Exists(path))
        {
            Assert.Fail($"Expected the cloud's matrix at {path}, which is not there.");
        }

        var text = File.ReadAllText(path);
        var open = text.IndexOf(opening, StringComparison.Ordinal);

        Assert.True(open >= 0, $"PermissionMatrix.php no longer declares {opening.TrimEnd(' ', '[', '=')}.");

        var close = text.IndexOf("\n    ];", open, StringComparison.Ordinal);

        Assert.True(close > open, $"{opening} in PermissionMatrix.php is not closed.");

        return text[(open + opening.Length)..close];
    }

    /// <summary>The plugin checkout, if this machine has one. Walks up from the binary.</summary>
    private static string? FindPlugin()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);

        while (at is not null)
        {
            var candidate = Path.GetFullPath(Path.Combine(at.FullName, PluginRelative));

            if (File.Exists(Path.Combine(candidate, MatrixPath)))
            {
                return candidate;
            }

            at = at.Parent;
        }

        return null;
    }
}
