using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data.Policy;
using Hospital.Data.Settings;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Serves the console's screens from the branch database.
/// </summary>
/// <remarks>
/// <para>
/// ONE SERVICE FOR EIGHTY-EIGHT SCREENS, because they differ in their
/// declaration and not in their behaviour. Writing eighty-eight repositories
/// would mean eighty-eight chances to forget the branch scope, the voided filter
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
    private readonly FactsReader _facts;

    public ScreenService(
        IDatabasePort db,
        IPermits permits,
        ActionPlanner planner,
        ScreenWriter writer,
        SchemaFacts schema,
        string branchId,
        FactsReader? facts = null)
    {
        _db = db;
        _permits = permits;
        _planner = planner;
        _writer = writer;
        _schema = schema;
        _branchId = branchId;
        _facts = facts ?? new FactsReader(db, branchId, TimeProvider.System);
    }

    private static Declaration Declaration => DeclarationLoader.Current;

    public async Task<NavView> NavAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);
        var sections = new List<NavSection>();

        // ── THE ORDER THE MENU IS READ IN ───────────────────────────────────
        //
        // `Declaration.Sections` arrives sorted by the cloud's own `order`,
        // which runs along the life of a patient — reception, ward, clinical,
        // pharmacy. That is the right order for the hospital and the wrong one
        // for a specialist: it puts a theatre nurse's own department below four
        // others she never opens.
        //
        // So the cloud ranks before it orders, in `TenantConsole::nav()`, and
        // this is that same ranking. The patient's-life order is kept WITHIN
        // each rank, so a receptionist — who works across the whole path and
        // therefore ranks every section she uses alike — sees no change at all.
        //
        // IT IS A STABLE SORT ON PURPOSE. `List.Sort` is not stable, and two
        // sections of equal rank and equal order would then swap between two
        // requests, which reads as a menu that will not sit still.
        var ranked = Declaration.Sections
            .Where(section => !section.Hidden)
            .OrderBy(section => Rank(permit, section))
            .ThenBy(section => section.Order)
            .ToList();

        foreach (var section in ranked)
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
                sections.Add(new NavSection(section.Id, section.Label, items) { Own = IsOwn(permit, section) });
            }
        }

        return new NavView(sections);
    }

    private static readonly HashSet<string> Everyones = new(StringComparer.Ordinal) { "overview", "messages" };

    /// <summary>
    /// Is this section the caller's own work? Overview and Messages are
    /// everybody's; any other section is theirs only when they may write in
    /// it. Rows with no module (the till, the inbox) do not count — every
    /// signed-in person has those, and counting them would make Billing a
    /// nurse's department because "My till" is in it.
    /// </summary>
    private static bool IsOwn(Permit permit, Section section)
    {
        if (Everyones.Contains(section.Id))
        {
            return true;
        }

        foreach (var screen in section.Items)
        {
            if (!string.IsNullOrEmpty(screen.Module) && permit.May(screen.Module, "create"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where a section sits for this person: their landing, their job, or
    /// somebody else's job that they may read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Transcribed from the cloud's <c>TenantConsole::rankOf()</c>, including
    /// the <c>order &lt; 20</c> test, which is how the cloud pins a section to
    /// the top: Overview is 10, and Messages, Catalogues and Billing were moved
    /// to 12, 14 and 16 by the 20 December change requests precisely so that
    /// they land in this band. Reading the band off `order` rather than off a
    /// list of ids is what makes that a cloud decision rather than a second one
    /// taken here.
    /// </para>
    /// <para>
    /// "Writes in" means <c>create</c>-or-better on ANY row of the section, not
    /// every row: a blood bank officer holds <c>all</c> on the fridge and
    /// <c>create</c> on donors, and one write makes the section hers. Ranking
    /// on <c>all</c> before <c>create</c> is what keeps rank 1 a DEPARTMENT
    /// rather than a list — a theatre nurse holds <c>create</c> in five
    /// sections and <c>all</c> in exactly one.
    /// </para>
    /// <para>
    /// A row with no module (the till, the inbox, the notice board) is
    /// session-only and cannot make a section somebody's own. Every signed-in
    /// person has those, so counting them would rank Messages as everybody's
    /// job and float it above the work they actually do.
    /// </para>
    /// </remarks>
    private static int Rank(Permit permit, Section section)
    {
        if (section.Order < 20)
        {
            return 0;
        }

        var best = 3;

        foreach (var screen in section.Items)
        {
            if (string.IsNullOrEmpty(screen.Module))
            {
                continue;
            }

            if (permit.May(screen.Module, "all"))
            {
                return 1;
            }

            if (permit.May(screen.Module, "create"))
            {
                best = 2;
            }
        }

        return best;
    }

    public async Task<ListView> ListAsync(
        ListQuery query,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var screen = Screen(query.Screen);

        // A SCREEN OF FIGURES IS NOT A LIST. Dashboard, the till, today's
        // sales and the rest are one object computed from many tables, which
        // the cloud does in its services; FactsReader does the same here, with
        // the same gate in front of it.
        if (!string.Equals(screen.Kind, "list", StringComparison.Ordinal))
        {
            var allowed = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

            Require(allowed, screen.Module, screen.Level);

            var figures = await _facts.ReadAsync(screen.Id, query, caller, allowed, cancellationToken)
                .ConfigureAwait(false);

            return new ListView(
                screen.Id,
                screen.Label,
                screen.About,
                screen.Empty,
                [],
                0,
                1,
                0,
                [],
                Offers(allowed, screen.Id),
                [])
            {
                Kind = screen.Kind,
                Facts = figures.Facts,
                Period = figures.Period,
                Args = figures.Args,
                Links = figures.Links,
            };
        }

        var spec = Spec(query.Screen);
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        Require(permit, screen.Module, screen.Level);

        var voidable = Voidable(spec.Table);

        var (sql, parameters) = QueryBuilder.List(
            spec, _branchId, caller.UserId, query.Q, query.Page, query.Size, query.Voided, voidable);

        await SettingsAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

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

        await SettingsAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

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
    /// SIXTEEN OF THE TWENTY PANELS ARE A LIST HUNG OFF A PARENT, and they are
    /// read with the same builder a list screen uses — the same branch scope,
    /// the same voided filter, the same derived columns. The other four (a bill,
    /// a claim form, a lab sheet, and what is left on a patient's package) are
    /// worked out in the cloud across several tables; those SAY SO, because an
    /// empty box reads as "this patient has none" and that is a different
    /// statement entirely.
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

        await SettingsAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

        var rows = await _db.QueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

        return (rows.Select(Shape).ToList(), null);
    }

    /// <summary>
    /// Bind the hospital's own settings that a screen's query asks for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE SCREEN NEEDS ONE SETTING, so the read is conditional on the statement
    /// naming it — the same bargain <see cref="QueryBuilder"/> strikes with
    /// <c>:user</c>, and for the same two reasons: a settings query on every
    /// screen open is a round trip nobody asked for, and Microsoft.Data.Sqlite
    /// refuses a parameter the statement never mentions, so binding it
    /// unconditionally would break the other ninety-nine.
    /// </para>
    /// <para>
    /// IT IS READ HERE AND NOT COMPILED INTO THE SPEC. The deposit policy is a
    /// row in <c>hms_settings</c> that arrives down the sync and changes under a
    /// running node; a value folded into the query at boot would hold whatever
    /// it was when the node started. And it is read through
    /// <see cref="SettingsRepository"/> rather than with a subquery of its own,
    /// because the narrowing — this branch's row, then the hospital-wide row,
    /// then the default — is a rule worth having in exactly one place.
    /// </para>
    /// </remarks>
    private async Task SettingsAsync(
        string sql,
        Dictionary<string, object?> parameters,
        CancellationToken cancellationToken)
    {
        if (!sql.Contains(":release_percent", StringComparison.Ordinal))
        {
            return;
        }

        var settings = await new SettingsRepository(_db)
            .LoadAsync(_branchId, cancellationToken)
            .ConfigureAwait(false);

        parameters["release_percent"] = settings.DepositReleasePercent;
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

        // THE TILL IS NOT ONE ROW FROM ONE FORM. Opening works out the shift
        // from the hospital's clock settings, closing sums what the shift took,
        // and extending moves a deadline; TillKeeper does all three, the cloud's way.
        if (TillKeeper.Handles(request.Action))
        {
            var tillValues = Plain(request.Values);
            var tillErrors = FieldCheck.Check(spec, tillValues, Array.Empty<string>());

            if (tillErrors.Count > 0)
            {
                throw new ScreenValidationException(tillErrors);
            }

            var shiftId = await _writer.Till
                .RunAsync(request.Action, request.Id, tillValues, caller, cancellationToken)
                .ConfigureAwait(false);

            return new WriteResult(shiftId, spec.Success ?? "Done.");
        }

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

        await GateAsync(request, cancellationToken).ConfigureAwait(false);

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
    /// The checks that are about the RECORD rather than about the form or the role.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY THERE IS A PLACE FOR THIS AT ALL. Everything else this class refuses
    /// is decided without looking at a row: the permission comes from the
    /// declaration, the planner's refusals come from the schema, and the field
    /// checks come from the form. A consultation fee is none of those — whether
    /// this write may proceed depends on what the cashier has taken against THIS
    /// visit — so it is asked here, after the form is known to be good and
    /// before anything is written.
    /// </para>
    /// <para>
    /// ONE ENTRY PER RULE, NAMED. A general hook would be an invitation to put
    /// business logic in a declarative writer, which is the thing this whole
    /// design is for not doing. Each entry is a rule the cloud also enforces,
    /// and is a line somebody can read against it.
    /// </para>
    /// </remarks>
    private async Task GateAsync(WriteRequest request, CancellationToken cancellationToken)
    {
        // Writing a consultation IS opening one, as far as the fee is
        // concerned. The cloud makes exactly this point: there are two ways into
        // a consultation — moving the visit into the queue and saving the note —
        // and a rule that lives in one of them holds for one of them.
        if (!string.Equals(request.Action, "visit.consultation", StringComparison.Ordinal))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Id) || !_schema.Has("hms_visits", "fee_required"))
        {
            return;
        }

        var rows = await _db.QueryAsync(
                "SELECT fee_required, consultation_fee FROM hms_visits WHERE id = :id AND is_voided = 0",
                new Dictionary<string, object?>(1) { ["id"] = request.Id },
                cancellationToken)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            // NOT THIS METHOD'S REFUSAL TO MAKE. A write against a visit that is
            // not here fails on its own foreign key, with that as the reason.
            return;
        }

        var feeRequired = Flag(rows[0], "fee_required");

        if (!feeRequired)
        {
            return;
        }

        var paid = await ConsultationFee
            .PaidTowardsAsync(_db, request.Id, cancellationToken)
            .ConfigureAwait(false);

        ConsultationFee.AssertCleared(feeRequired, Amount(rows[0], "consultation_fee"), paid);
    }

    /// <summary>A 0/1 column, however the driver and the sync left it.</summary>
    private static bool Flag(IDataRow row, string column) => Amount(row, column) != 0;

    /// <summary>A whole number column, however the driver and the sync left it.</summary>
    /// <remarks>
    /// The sync inserts whatever JSON the cloud sent, so an integer column can
    /// hold the string "1" on a row this node did not write itself.
    /// </remarks>
    private static long Amount(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null or DBNull => 0,
            long whole => whole,
            int small => small,
            bool flag => flag ? 1 : 0,
            double real => (long)Math.Round(real, MidpointRounding.AwayFromZero),
            decimal exact => (long)Math.Round(exact, MidpointRounding.AwayFromZero),
            string text when long.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => 0,
        };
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

            string? why = null;
            var supported = TillKeeper.Handles(key) || _planner.Supports(key, out why);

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
