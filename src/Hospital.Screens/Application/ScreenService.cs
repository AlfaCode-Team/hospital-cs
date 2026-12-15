using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Serves the console's screens from the branch database.
/// </summary>
/// <remarks>
/// <para>
/// ONE SERVICE FOR SEVENTY-SIX SCREENS, because they differ in their
/// declaration and not in their behaviour. Writing seventy-six repositories
/// would mean seventy-six chances to forget the branch scope, the voided filter
/// or the permission check; here each is in exactly one place and every screen
/// gets it.
/// </para>
/// <para>
/// THE GATE IS THE CLOUD'S GATE. A screen's <c>module</c> and <c>level</c> come
/// from the cloud's own declaration and are checked against the same
/// <c>PermissionMatrix</c> the cloud compiles from, so a nurse who cannot open
/// the till upstairs cannot open it here either — and, just as important, sees
/// the same menu in both places.
/// </para>
/// </remarks>
public sealed class ScreenService : IScreenService
{
    private readonly IDatabasePort _db;
    private readonly IPermits _permits;
    private readonly ActionPlanner _planner;
    private readonly ScreenWriter _writer;
    private readonly SchemaFacts _schema;
    private readonly string _branchId;

    public ScreenService(
        IDatabasePort db,
        IPermits permits,
        ActionPlanner planner,
        ScreenWriter writer,
        SchemaFacts schema,
        string branchId)
    {
        _db = db;
        _permits = permits;
        _planner = planner;
        _writer = writer;
        _schema = schema;
        _branchId = branchId;
    }

    private static Declaration Declaration => DeclarationLoader.Current;

    public async Task<NavView> NavAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);
        var sections = new List<NavSection>();

        foreach (var section in Declaration.Sections)
        {
            var items = new List<NavItem>();

            foreach (var screen in section.Items)
            {
                if (!Allows(permit, screen.Module, screen.Level))
                {
                    continue;
                }

                items.Add(new NavItem(
                    screen.Id,
                    screen.Label,
                    screen.Icon,
                    screen.About,
                    screen.Kind,
                    Allows(permit, screen.Module, "create")));
            }

            // A SECTION WITH NOTHING IN IT IS NOT A SECTION. An empty "Blood
            // bank" heading tells a cashier that a blood bank exists and that
            // they are shut out of it; dropping the heading tells them nothing,
            // which is what they are owed.
            if (items.Count > 0)
            {
                sections.Add(new NavSection(section.Id, section.Label, items));
            }
        }

        return new NavView(sections);
    }

    public async Task<ListView> ListAsync(
        ListQuery query,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var screen = Screen(query.Screen);
        var spec = Spec(query.Screen);
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        Require(permit, screen.Module, screen.Level);

        var voidable = Voidable(spec.Table);

        var (sql, parameters) = QueryBuilder.List(
            spec, _branchId, caller.UserId, query.Q, query.Page, query.Size, query.Voided, voidable);

        var rows = await _db.QueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

        var (countSql, countParameters) = QueryBuilder.Count(
            spec, _branchId, caller.UserId, query.Q, query.Voided, voidable);

        var total = await _db.ScalarAsync<long>(countSql, countParameters, cancellationToken)
            .ConfigureAwait(false);

        return new ListView(
            screen.Id,
            screen.Label,
            screen.About,
            screen.Empty,
            rows.Select(Shape).ToList(),
            total,
            Math.Max(query.Page, 1),
            query.Size <= 0 ? QueryBuilder.DefaultPageSize : Math.Min(query.Size, QueryBuilder.MaxPageSize),
            spec.Omit,
            Offers(permit, screen.Id),
            Columns(screen.Row));
    }

    public async Task<DetailView> DetailAsync(
        DetailQuery query,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        if (!Declaration.Details.TryGetValue(query.Screen, out var detail))
        {
            throw new KeyNotFoundException($"no record of kind '{query.Screen}' opens on this node.");
        }

        var spec = Spec(query.Screen);
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        Require(permit, detail.Module, detail.Level);

        var (sql, parameters) = QueryBuilder.One(spec, _branchId, caller.UserId, query.Id);

        var row = await _db.QueryOneAsync(sql, parameters, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException(
                $"no {detail.Title.ToLowerInvariant()} here with that id. It may belong to another branch.");

        var panels = new List<PanelView>();

        foreach (var panel in detail.Panels)
        {
            // A PANEL IS A SCREEN TOO. Where its rows come from a list this node
            // already knows how to read, it is filled; where they do not, it is
            // offered empty rather than left out, so the person can see that the
            // record HAS allergies recorded somewhere even when this release
            // cannot show them.
            if (!Allows(permit, panel.Module ?? detail.Module, panel.Level ?? "view"))
            {
                continue;
            }

            var filled = await PanelAsync(detail.Slug, panel, query.Id, cancellationToken)
                .ConfigureAwait(false);

            panels.Add(new PanelView(
                panel.Id,
                panel.Label,
                filled.Note ?? panel.Empty,
                filled.Rows,
                Columns(panel.Row)));
        }

        return new DetailView(
            detail.Slug,
            detail.Title,
            detail.About,
            Shape(row),
            detail.Head,
            panels,
            Offers(permit, detail.Slug));
    }


    /// <summary>How many rows a panel shows beside a record.</summary>
    /// <remarks>
    /// A CAP, NOT A PAGER. A panel is context beside a record, not a list to
    /// work through, and a patient with four hundred visits should not push
    /// their own details off the top of the screen. The screen for that list is
    /// one press away in the tree.
    /// </remarks>
    private const int PanelRows = 25;

    /// <summary>
    /// One panel's rows, where this node knows how to read them.
    /// </summary>
    /// <remarks>
    /// FIFTEEN OF THE EIGHTEEN PANELS ARE A LIST HUNG OFF A PARENT, and they are
    /// read with the same builder a list screen uses — the same branch scope,
    /// the same voided filter, the same derived columns. The other three (a
    /// bill, a claim form, a lab sheet) are documents the cloud assembles across
    /// several tables; those SAY SO, because an empty box reads as "this patient
    /// has none" and that is a different statement entirely.
    /// </remarks>
    private async Task<(IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, string? Note)> PanelAsync(
        string slug,
        Panel panel,
        string parentId,
        CancellationToken cancellationToken)
    {
        if (!Declaration.Panels.TryGetValue(slug + "." + panel.Id, out var spec))
        {
            return (
                Array.Empty<IReadOnlyDictionary<string, object?>>(),
                "This one is put together in the cloud out of several tables, so it is not shown here.");
        }

        var (sql, parameters) = QueryBuilder.Panel(
            spec,
            _branchId,
            parentId,
            PanelRows,
            Voidable(spec.Query.Table));

        var rows = await _db.QueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

        return (rows.Select(Shape).ToList(), null);
    }

    public async Task<FormView> FormAsync(
        string action,
        string? id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var spec = Action(action);
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        Require(permit, spec.Module, spec.Level ?? "create");

        var groups = new List<FormGroup>();

        foreach (var group in spec.Groups)
        {
            var fields = group.Fields
                .Where(f => !f.ArgsOnly)
                .Select(f => new FormField(
                    f.Name, f.Label, f.Type, f.Required, f.Max, f.Min, f.Help, f.Span, f.Options))
                .ToList();

            if (fields.Count > 0)
            {
                groups.Add(new FormGroup(group.Label, fields));
            }
        }

        // THE BOXES ARE FILLED IN FOR A CORRECTION, AND ONLY FOR A CORRECTION.
        //
        // "Correct a medicine" opening empty is not a blank slate, it is a form
        // that reads as though it were asking which medicine — its first group
        // is literally headed "Which medicine" — while the person is already
        // standing on that medicine's page. Worse, every box left alone is a
        // box the writer leaves alone, so the correction they actually made
        // saved and the rest silently did not change.
        //
        // An INSERT has nothing to show. A TRANSITION and a VOID ask for what
        // happens NEXT - the new status, the reason - and filling those with the
        // row's current state would be a prompt to repeat it. So: updates only.
        IReadOnlyDictionary<string, object?>? values = null;
        var keepsBlank = false;

        if (!string.IsNullOrWhiteSpace(id)
            && _planner.Plans.TryGetValue(spec.Key, out var plan)
            && plan.Op == WriteOp.Update)
        {
            keepsBlank = true;
            values = await CurrentAsync(plan, id!, cancellationToken).ConfigureAwait(false);
        }

        return new FormView(
            spec.Key,
            spec.Title,
            spec.Submit,
            spec.Args.Count > 0,
            groups,
            values,
            keepsBlank);
    }

    /// <summary>
    /// The row an update is about to change, as it stands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE SAME WHERE CLAUSE THE WRITE USES, branch included. Reading without it
    /// would show a clerk a sibling branch's row whenever an id was pasted, and
    /// the update that followed would quietly match nothing — a save that
    /// reports success and changes a row the clerk never saw, or none at all.
    /// </para>
    /// <para>
    /// The columns are <see cref="WritePlan.Fields"/> and nothing else: every one
    /// of them was looked up in the live schema when this node started, which is
    /// what makes it safe to put them in the SELECT list, and they are exactly
    /// the columns this action is allowed to write. A form cannot learn a column
    /// its own action could not have changed.
    /// </para>
    /// <para>
    /// A MISSING ROW IS NOT AN ERROR HERE. The console draws the form either way
    /// and the write itself refuses an id that is not there, with a message that
    /// says so. Throwing would turn "this record was voided while the list was
    /// open" into a dead button with no explanation.
    /// </para>
    /// </remarks>
    private async Task<IReadOnlyDictionary<string, object?>?> CurrentAsync(
        WritePlan plan,
        string id,
        CancellationToken cancellationToken)
    {
        if (plan.Fields.Count == 0)
        {
            return null;
        }

        var sql = "SELECT " + string.Join(", ", plan.Fields.Select(c => '"' + c + '"'))
            + " FROM \"" + plan.Table + "\" WHERE id = :id AND branch_id = :branch";

        var row = await _db.QueryOneAsync(
                sql,
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["branch"] = _branchId,
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        // NULL COLUMNS ARE LEFT OUT RATHER THAN SENT AS NULL. The console fills a
        // box from what is here and leaves the rest empty, and an empty box and a
        // box holding "null" are very different things to look at.
        var current = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var column in plan.Fields)
        {
            // The indexer answers null for a column that is absent AND for one
            // holding SQL NULL, which is the one place those two mean the same
            // thing: either way there is nothing to put in the box.
            var value = row[column];

            if (value is not null)
            {
                current[column] = value;
            }
        }

        return current;
    }

    public async Task<WriteResult> WriteAsync(
        WriteRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var spec = Action(request.Action);
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        // THE GATE BEFORE THE PLAN, and before the form is even looked at. An
        // action a role may not run must not be able to make this node parse
        // its body, let alone reach the planner.
        Require(permit, spec.Module, spec.Level ?? "create");

        if (!_planner.Supports(request.Action, out var why))
        {
            throw new NotSupportedException(why);
        }

        var plan = _planner.Plans[request.Action];

        // THE BODY ARRIVES AS JSON, NOT AS VALUES THIS NODE CAN WRITE.
        //
        // The codec fills `Values` with JsonElement, and SQLite answers a
        // JsonElement with "No mapping exists from object type
        // System.Text.Json.JsonElement to a known managed provider native type"
        // — a 500, at the moment of saving, after the form validated. The test
        // suite never saw it, because a test passes a string and a long
        // directly. Found by pressing Save in a browser.
        var values = Plain(request.Values);

        var errors = FieldCheck.Check(spec, values, plan.Mandatory);

        if (errors.Count > 0)
        {
            throw new ScreenValidationException(errors);
        }

        var id = await _writer.ExecuteAsync(
                spec,
                plan,
                request.Id,
                values,
                caller,
                cancellationToken)
            .ConfigureAwait(false);

        return new WriteResult(id, spec.Success ?? "Done.");
    }


    /// <summary>
    /// The submitted form as values a database can take.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A JSON number becomes a long where it is whole and a double otherwise,
    /// because a quantity written as 2.0 is still two and storing it as a float
    /// makes it compare unequal to the integer 2 for ever. A JSON null is left
    /// as null rather than as the string "null", which is the kind of value that
    /// reads correctly on a screen and is wrong in every query.
    /// </para>
    /// <para>
    /// Anything else — an object, an array — is refused rather than flattened.
    /// A form that sends one is a line-item grid, and those are already refused
    /// by name at the planner, so reaching here with one means something new is
    /// happening and a stored JSON blob is the wrong way to find out.
    /// </para>
    /// </remarks>
    private static Dictionary<string, object?> Plain(IReadOnlyDictionary<string, object?> values)
    {
        var plain = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var (key, value) in values)
        {
            plain[key] = value switch
            {
                System.Text.Json.JsonElement json => FromJson(key, json),
                _ => value,
            };
        }

        return plain;
    }

    private static object? FromJson(string key, System.Text.Json.JsonElement json) =>
        json.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => json.GetString(),
            System.Text.Json.JsonValueKind.True => 1L,
            System.Text.Json.JsonValueKind.False => 0L,
            System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => null,
            System.Text.Json.JsonValueKind.Number => json.TryGetInt64(out var whole)
                ? whole
                : json.GetDouble(),
            _ => throw new ScreenValidationException(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [key] = "this node cannot take a list or a nested record on a form.",
                }),
        };

    private static ActionSpec Action(string key) =>
        Declaration.Actions.TryGetValue(key, out var spec)
            ? spec
            : throw new KeyNotFoundException($"this node has no action called '{key}'.");

    /// <summary>Every action this caller may run from this screen.</summary>
    private IReadOnlyList<ActionOffer> Offers(Permit permit, string screen)
    {
        var offers = new List<ActionOffer>();

        foreach (var (key, action) in Declaration.Actions)
        {
            if (!string.Equals(action.Screen, screen, StringComparison.Ordinal))
            {
                continue;
            }

            if (!Allows(permit, action.Module, action.Level ?? "create"))
            {
                continue;
            }

            var supported = _planner.Supports(key, out var why);

            offers.Add(new ActionOffer(key, action.Title, action.Submit, action.Method, supported, why));
        }

        offers.Sort((a, b) => string.CompareOrdinal(a.Title, b.Title));

        return offers;
    }

    private bool Voidable(string table) => _schema.Has(table, "is_voided");

    private static Screen Screen(string id) =>
        Declaration.Screens.TryGetValue(id, out var screen)
            ? screen
            : throw new KeyNotFoundException($"this node has no screen called '{id}'.");

    private static QuerySpec Spec(string id) =>
        Declaration.Queries.TryGetValue(id, out var spec)
            ? spec
            : throw new KeyNotFoundException(
                $"'{id}' is a screen this node knows but cannot read: it has no query spec.");

    private static bool Allows(Permit permit, string? module, string? level) =>
        // A SCREEN WITH NO MODULE IS OPEN TO ANYONE SIGNED IN. Three of them
        // are — the shift till, the inbox, the notice board — because they show
        // a person their own work and gating them by department would hide a
        // nurse's own messages from her.
        string.IsNullOrEmpty(module) || permit.May(module, level ?? "view");

    private static void Require(Permit permit, string? module, string? level)
    {
        if (!Allows(permit, module, level))
        {
            permit.Require(module ?? "", level ?? "view");
        }
    }

    /// <summary>
    /// A row as the console wants it.
    /// </summary>
    /// <remarks>
    /// Columns that carry a password hash or a token never leave this method,
    /// whatever a screen's spec asks for. `SELECT t.*` is what makes a synced
    /// column visible the day it lands, and it is also what would send
    /// `password_hash` to a browser the day somebody points a screen at
    /// `hms_users` — which one of them does.
    /// </remarks>

    /// <summary>
    /// The columns a list shows, in the order it shows them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE CLOUD ALREADY DECIDED THIS AND IT IS NOT A GRID. Each screen declares
    /// a <c>row</c> — a pill, a title, some meta — because the cloud's console
    /// draws a list as cards. This node draws a table, which is the right shape
    /// for a keyboard and a desk, but the CHOICE of what belongs on a row is the
    /// hospital's and is already made.
    /// </para>
    /// <para>
    /// MEASURED, NOT ASSUMED: without this the patients list came out
    /// THIRTY-TWO columns wide — a full name squeezed to two characters a line
    /// and `branch_id`, `rev` and `device_id` taking a third of the screen.
    /// Those three are sync bookkeeping; nobody at a desk has ever needed to
    /// read a revision number.
    /// </para>
    /// <para>
    /// A screen with no row spec falls back to every column, because showing too
    /// much is recoverable and showing nothing is not.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> Columns(RowSpec? row)
    {
        if (row is null)
        {
            return Array.Empty<string>();
        }

        var columns = new List<string>();

        void Add(string? column)
        {
            if (!string.IsNullOrWhiteSpace(column) && !columns.Contains(column))
            {
                columns.Add(column);
            }
        }

        Add(row.Pill);
        Add(row.Title);

        foreach (var meta in row.Meta)
        {
            Add(meta);
        }

        return columns;
    }

    private static IReadOnlyDictionary<string, object?> Shape(IDataRow row)
    {
        var shaped = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var column in row.Columns)
        {
            if (Secret(column))
            {
                continue;
            }

            shaped[column] = row[column];
        }

        return shaped;
    }

    private static bool Secret(string column) =>
        column.Contains("password", StringComparison.OrdinalIgnoreCase)
        || column.Contains("token", StringComparison.OrdinalIgnoreCase)
        || column.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || column.EndsWith("_enc", StringComparison.OrdinalIgnoreCase)
        || column.Contains("fingerprint", StringComparison.OrdinalIgnoreCase);
}
