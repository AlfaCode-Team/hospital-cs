using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Reads the two embedded declaration files once, at startup, into
/// <see cref="Declaration"/>.
/// </summary>
/// <remarks>
/// <para>
/// IT THROWS RATHER THAN RETURNING A PARTIAL CONSOLE. A missing resource, a
/// screen with no query spec, or a spec for a screen that does not exist are all
/// failures of the build that produced this binary, and the honest moment to
/// report them is the moment the node starts — not the first time a clerk opens
/// the screen that happens to be the broken one.
/// </para>
/// <para>
/// Parsed once into a static: the files are a few hundred kilobytes, they cannot
/// change while the process lives, and every request reads them.
/// </para>
/// </remarks>
public static class DeclarationLoader
{
    private const string ManifestResource = "console/manifest.json";
    private const string ScreensResource = "console/screens.json";

    private static readonly Lazy<Declaration> Cached = new(Build, isThreadSafe: true);

    /// <summary>The declaration this binary was built with.</summary>
    public static Declaration Current => Cached.Value;

    private static Declaration Build()
    {
        using var manifest = JsonDocument.Parse(Read(ManifestResource));
        using var screens = JsonDocument.Parse(Read(ScreensResource));

        var root = manifest.RootElement;
        var sections = new List<Section>();
        var byId = new Dictionary<string, Screen>(StringComparer.Ordinal);

        foreach (var section in root.GetProperty("sections").EnumerateArray())
        {
            var items = new List<Screen>();

            foreach (var item in section.GetProperty("items").EnumerateArray())
            {
                var screen = ReadScreen(item);

                // A DUPLICATE ID WOULD SHADOW A SCREEN SILENTLY. The generator
                // refuses them too; this is the second lock, because the file
                // can also arrive from a build that skipped the generator.
                if (!byId.TryAdd(screen.Id, screen))
                {
                    throw new InvalidOperationException(
                        $"the console declaration has two screens called '{screen.Id}'.");
                }

                items.Add(screen);
            }

            sections.Add(new Section(
                section.GetProperty("id").GetString() ?? "",
                section.GetProperty("label").GetString() ?? "",
                section.TryGetProperty("order", out var order) ? order.GetInt32() : 0,
                section.TryGetProperty("hidden", out var hidden) && hidden.GetBoolean(),
                items));
        }

        sections.Sort((a, b) => a.Order.CompareTo(b.Order));

        var details = new Dictionary<string, DetailType>(StringComparer.Ordinal);

        foreach (var entry in root.GetProperty("details").EnumerateObject())
        {
            details[entry.Name] = ReadDetail(entry.Name, entry.Value);
        }

        var actions = new Dictionary<string, ActionSpec>(StringComparer.Ordinal);

        foreach (var entry in root.GetProperty("actions").EnumerateObject())
        {
            actions[entry.Name] = ReadAction(entry.Name, entry.Value);
        }

        var queries = new Dictionary<string, QuerySpec>(StringComparer.Ordinal);

        foreach (var entry in screens.RootElement.GetProperty("screens").EnumerateObject())
        {
            queries[entry.Name] = ReadQuery(entry.Name, entry.Value);
        }

        // A RECORD THAT OPENS WITHOUT A LIST IN FRONT OF IT STILL NEEDS A QUERY.
        // Two of the fifty-one — a gate pass and a receipt — are printed from an
        // id and have no screen in the sidebar, so their spec is authored under
        // `details` instead. It is the SAME spec: `DetailAsync` looks a record's
        // query up by the same name a list screen uses, and before this block
        // existed both of them answered "a screen this node cannot read".
        if (screens.RootElement.TryGetProperty("details", out var records))
        {
            foreach (var entry in records.EnumerateObject())
            {
                queries[entry.Name] = ReadQuery(entry.Name, entry.Value);
            }
        }

        var actionTables = new Dictionary<string, string>(StringComparer.Ordinal);

        if (screens.RootElement.TryGetProperty("action_tables", out var extra))
        {
            foreach (var entry in extra.EnumerateObject())
            {
                actionTables[entry.Name] = entry.Value.GetString() ?? "";
            }
        }

        var panels = new Dictionary<string, PanelSpec>(StringComparer.Ordinal);

        if (screens.RootElement.TryGetProperty("panels", out var declared))
        {
            foreach (var entry in declared.EnumerateObject())
            {
                panels[entry.Name] = new PanelSpec(
                    ReadQuery(entry.Name, entry.Value),
                    entry.Value.GetProperty("parent").GetString() ?? "");
            }
        }

        Check(byId, details, queries);
        CheckPanels(details, panels);

        return new Declaration(sections, byId, details, actions, queries, actionTables, panels);
    }

    /// <summary>
    /// The two files have to describe the same console.
    /// </summary>
    /// <remarks>
    /// A list screen with no query is a menu row that answers an error, and a
    /// query for a screen or record nobody can reach is dead weight that will
    /// rot. Both are caught here, named, and fatal.
    /// </remarks>
    private static void Check(
        IReadOnlyDictionary<string, Screen> screens,
        IReadOnlyDictionary<string, DetailType> details,
        IReadOnlyDictionary<string, QuerySpec> queries)
    {
        var missing = screens.Values
            .Where(s => string.Equals(s.Kind, "list", StringComparison.Ordinal))
            .Select(s => s.Id)
            .Where(id => !queries.ContainsKey(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "these list screens have no query spec in console-screens.json: "
                + string.Join(", ", missing));
        }

        // A QUERY MAY BELONG TO A SCREEN OR TO A RECORD, and nothing else. A
        // record that opens from an id without a list in front of it is still
        // something this node reads; a key that is neither is a typo, and the
        // screen it was meant for is the one that answers an error.
        var orphans = queries.Keys
            .Where(id => !screens.ContainsKey(id) && !details.ContainsKey(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        if (orphans.Count > 0)
        {
            throw new InvalidOperationException(
                "console-screens.json has queries for screens that do not exist: "
                + string.Join(", ", orphans));
        }
    }

    private static Screen ReadScreen(JsonElement e) =>
        new(
            e.GetProperty("id").GetString() ?? "",
            e.GetProperty("label").GetString() ?? "",
            Text(e, "icon"),
            Text(e, "about"),
            Text(e, "module"),
            Text(e, "level"),
            e.GetProperty("path").GetString() ?? "",
            e.GetProperty("kind").GetString() ?? "list",
            Text(e, "empty"),
            ReadRow(e));

    private static DetailType ReadDetail(string slug, JsonElement e)
    {
        var panels = new List<Panel>();

        if (e.TryGetProperty("panels", out var list))
        {
            foreach (var p in list.EnumerateArray())
            {
                panels.Add(new Panel(
                    Text(p, "id") ?? "",
                    Text(p, "label") ?? "",
                    Text(p, "path") ?? "",
                    Text(p, "kind") ?? "list",
                    Text(p, "module"),
                    Text(p, "level"),
                    Text(p, "empty"),
                    ReadRow(p)));
            }
        }

        return new DetailType(
            slug,
            e.GetProperty("path").GetString() ?? "",
            Text(e, "module") ?? "",
            Text(e, "level") ?? "view",
            Text(e, "title") ?? slug,
            Text(e, "about"),
            ReadRow(e),
            Strings(e, "head"),
            panels,
            Strings(e, "actions"));
    }

    private static ActionSpec ReadAction(string key, JsonElement e)
    {
        var groups = new List<FieldGroup>();

        if (e.TryGetProperty("groups", out var list))
        {
            foreach (var g in list.EnumerateArray())
            {
                var fields = new List<Field>();

                if (g.TryGetProperty("fields", out var fs))
                {
                    foreach (var f in fs.EnumerateArray())
                    {
                        fields.Add(ReadField(f));
                    }
                }

                groups.Add(new FieldGroup(Text(g, "label"), fields));
            }
        }

        return new ActionSpec(
            key,
            Text(e, "method") ?? "POST",
            Text(e, "path") ?? "",
            Strings(e, "args"),
            Text(e, "module"),
            Text(e, "level"),
            Text(e, "screen"),
            Text(e, "title") ?? key,
            Text(e, "submit"),
            Text(e, "success"),
            groups);
    }

    private static Field ReadField(JsonElement f)
    {
        Dictionary<string, string>? options = null;

        if (f.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Object)
        {
            options = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var choice in o.EnumerateObject())
            {
                options[choice.Name] = choice.Value.ToString();
            }
        }

        return new Field(
            f.GetProperty("name").GetString() ?? "",
            Text(f, "label") ?? "",
            Text(f, "type") ?? "text",
            Flag(f, "required"),
            Flag(f, "args_only"),
            Number(f, "max"),
            Number(f, "min"),
            Text(f, "help"),
            Number(f, "span"),
            options);
    }

    /// <summary>
    /// A panel query must name a panel that exists.
    /// </summary>
    /// <remarks>
    /// The other direction is deliberately NOT fatal. Four of the twenty
    /// panels — a bill, a claim form, a lab sheet, and what is left on a
    /// patient's package — are worked out in the cloud across several tables,
    /// and this node says so on the panel instead of pretending. A spec pointing at nothing, though, is a typo that
    /// would show as an empty panel for ever.
    /// </remarks>
    private static void CheckPanels(
        IReadOnlyDictionary<string, DetailType> details,
        IReadOnlyDictionary<string, PanelSpec> panels)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (slug, detail) in details)
        {
            foreach (var panel in detail.Panels)
            {
                known.Add(slug + "." + panel.Id);
            }
        }

        var orphans = panels.Keys.Where(k => !known.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();

        if (orphans.Count > 0)
        {
            throw new InvalidOperationException(
                "console-screens.json has panel queries for panels that do not exist: "
                + string.Join(", ", orphans));
        }
    }

    private static QuerySpec ReadQuery(string screen, JsonElement e)
    {
        var columns = new Dictionary<string, Derived>(StringComparer.Ordinal);

        if (e.TryGetProperty("columns", out var cols))
        {
            foreach (var c in cols.EnumerateObject())
            {
                columns[c.Name] = new Derived(
                    Text(c.Value, "alias"),
                    c.Value.TryGetProperty("join", out var j)
                        ? new Join(
                            j.GetProperty("via").GetString() ?? "",
                            j.GetProperty("table").GetString() ?? "",
                            j.GetProperty("column").GetString() ?? "")
                        : null,
                    Text(c.Value, "expr"));
            }
        }

        return new QuerySpec(
            screen,
            e.GetProperty("table").GetString() ?? "",
            Text(e, "order"),
            Text(e, "where"),
            Strings(e, "search"),
            columns,
            Strings(e, "omit"),
            Text(e, "group"));
    }

    private static RowSpec? ReadRow(JsonElement e)
    {
        if (!e.TryGetProperty("row", out var r) || r.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new RowSpec(Text(r, "title"), Strings(r, "meta"), Text(r, "pill"), Text(r, "link"));
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : null;

    private static IReadOnlyList<string> Strings(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();

        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                list.Add(item.GetString() ?? "");
            }
        }

        return list;
    }

    private static string Read(string resource)
    {
        var assembly = typeof(DeclarationLoader).GetTypeInfo().Assembly;

        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException(
                $"the console declaration '{resource}' is not embedded in this build. "
                + "Hospital.Screens.csproj names it as an EmbeddedResource with that LogicalName.");

        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
