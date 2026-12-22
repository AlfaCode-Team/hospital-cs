using System;
using System.Collections.Generic;
using System.Linq;
using Hospital.Data;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Works out what each of the console's actions does to the branch database, and
/// refuses to guess.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD DECLARES THE FORM, NOT THE WRITE. Its console says that
/// <c>blood.unit-discard</c> is a POST to <c>/blood/units/{id}/discard</c> with
/// a reason; which columns that sets lives in a PHP service. Hand-copying two
/// hundred and fifty of those into C# would be two hundred and fifty
/// chances to set the wrong column on a clinical record.
/// </para>
/// <para>
/// So this does not copy them. It reads the PATTERN in the path — a verb tail is
/// a state change, a noun tail is a child record, a PUT is a correction, a
/// DELETE is a void — and resolves each pattern against the SCHEMA THAT IS
/// ACTUALLY THERE. Every column it would write is looked up before the node
/// serves a single request. An action whose columns are not in this branch's
/// schema gets no plan and is reported unsupported, by name, with the column
/// that was missing.
/// </para>
/// <para>
/// THAT IS WHY A WRONG GUESS CANNOT REACH A PATIENT RECORD. The failure mode of
/// a pattern that does not fit is a greyed button and a sentence, not a write to
/// a column that happened to exist and meant something else.
/// </para>
/// </remarks>
public sealed class ActionPlanner
{
    /// <summary>
    /// Verb tails, and the state each one records.
    /// </summary>
    /// <remarks>
    /// Read as: when the path ends in this word, set <c>status</c> to the given
    /// value if the table has one, and stamp <c>{verb}_at</c> and <c>{verb}_by</c>
    /// if the table has those. Anything the table lacks is simply not set — a
    /// table without a <c>status</c> still gets its timestamps.
    /// </remarks>
    private static readonly Dictionary<string, Transition> Verbs = new(StringComparer.Ordinal)
    {
        ["cancel"] = new("cancelled", "cancelled_at", "cancelled_by", "cancel_reason"),
        ["close"] = new("closed", "closed_at", "closed_by", null),
        ["complete"] = new("completed", "completed_at", "completed_by", null),
        ["submit"] = new("submitted", "submitted_at", "submitted_by", null),
        ["approve"] = new("approved", "approved_at", "approved_by", null),
        ["dispatch"] = new("dispatched", "dispatched_at", "dispatched_by", null),
        ["acknowledge"] = new("acknowledged", "acknowledged_at", "acknowledged_by", null),
        ["perform"] = new("performed", "performed_at", "performed_by", null),
        ["collect"] = new("collected", "collected_at", "collected_by", null),
        ["start"] = new("started", "started_at", "started_by", null),
        ["issue"] = new("issued", "issued_at", "issued_by", null),
        ["discharge"] = new("discharged", "discharged_at", "discharged_by", null),
        ["arrive"] = new("arrived", "arrived_at", null, null),
        ["postpone"] = new("postponed", "postponed_at", "postponed_by", "postpone_reason"),
        ["reconcile"] = new(null, "reconciled_at", "reconciled_by", null),
        ["discard"] = new("discarded", null, null, "discard_reason"),
        ["quarantine"] = new(null, null, null, "quarantine_reason"),
        ["defer"] = new(null, null, null, "deferral_reason"),
        ["unlock"] = new(null, null, null, null),
        ["done"] = new(null, "done_at", null, null),
        ["ready"] = new("ready", null, null, null),
        ["reopen"] = new("draft", null, null, null),
        ["resume"] = new("open", null, null, null),
        ["reinstate"] = new("active", null, null, null),
        ["release"] = new("released", "released_at", "released_by", null),
        ["screen"] = new(null, "screened_at", "screened_by", null),
        ["revoke"] = new(null, "revoked_at", "revoked_by", "revoke_reason"),
        ["dispense"] = new("dispensed", "dispensed_at", "dispensed_by", null),
        ["decision"] = new(null, "decided_at", "decided_by", "decision_notes"),
        ["write-off"] = new("written_off", null, null, null),
        ["response"] = new(null, "responded_at", "responded_by", null),
        ["move"] = new(null, null, null, null),
        ["status"] = new(null, null, null, null),
        ["reschedule"] = new(null, null, null, null),
        ["attach"] = new(null, null, null, null),
        ["due-date"] = new(null, null, null, null),
        ["refresh"] = new(null, "generated_at", "generated_by", null),
        ["verify"] = new(null, "last_verified_at", null, null),
    };

    /// <summary>Verb tails that set a boolean rather than a status.</summary>
    private static readonly Dictionary<string, (string Column, long Value)> Flags =
        new(StringComparer.Ordinal)
        {
            ["activate"] = ("is_active", 1),
            ["deactivate"] = ("is_active", 0),
            ["quarantine-set"] = ("is_quarantined", 1),
        };

    /// <summary>Tails that are a void by another name.</summary>
    private static readonly HashSet<string> Voids = new(StringComparer.Ordinal) { "void", "remove" };

    /// <summary>
    /// Tails whose table cannot be found by name, and the one that is right.
    /// </summary>
    /// <remarks>
    /// EVERY ENTRY HERE EXISTS BECAUSE GUESSING GOT IT WRONG. The worst was
    /// <c>po.receive</c>: a goods receipt posts to <c>hms_stock_batches</c>, and
    /// name-matching on "deliveries" found <c>hms_deliveries</c> — the MATERNITY
    /// table. Nothing but the parent-column check stood between that and a
    /// purchase order written into the birth register, which is why that check
    /// runs on every plan and why these are spelled out rather than inferred.
    /// </remarks>
    private static readonly Dictionary<string, (string Table, string? Parent)> Aliases =
        new(StringComparer.Ordinal)
        {
            ["allergies"] = ("hms_patient_allergies", null),
            ["charges"] = ("hms_bill_items", null),
            ["rounds"] = ("hms_nursing_rounds", null),
            ["anc"] = ("hms_anc_visits", null),
            ["postnatal"] = ("hms_postnatal_visits", null),
            ["consents"] = ("hms_theatre_consents", null),
            ["checklists"] = ("hms_theatre_checklists", null),
            ["counts"] = ("hms_theatre_counts", null),
            ["report"] = ("hms_imaging_reports", null),
            ["results"] = ("hms_lab_results", "lab_order_id"),
            ["entries"] = ("hms_stock_count_items", "stock_count_id"),
            ["read"] = ("hms_message_reads", null),
            ["services"] = ("hms_asset_services", "asset_id"),
            ["transfer"] = ("hms_bed_assignments", null),
            ["receive"] = ("hms_stock_batches", null),
            ["amend"] = ("hms_operation_note_amendments", "note_id"),
            ["screenings"] = ("hms_screenings", null),
            ["births"] = ("hms_births", null),
            ["units"] = ("hms_blood_units", null),
            ["reactions"] = ("hms_transfusion_reactions", "transfusion_id"),
            ["elements"] = ("hms_dhis2_elements", "dataset_id"),
        };

    /// <summary>
    /// Actions whose table is not the one their screen lists, and the literals
    /// that come with it.
    /// </summary>
    /// <remarks>
    /// A SCREEN IS NOT ALWAYS THE TABLE IT WRITES. The wards screen lists wards
    /// and its "Add bed" action writes <c>hms_beds</c>; the stock screen lists
    /// medicines and its actions write <c>hms_stock_movements</c>. Falling back
    /// to the screen's own table put a bed into the ward register, which is the
    /// kind of thing that is only ever found by reading the plan.
    /// </remarks>
    private static readonly Dictionary<string, (string Table, IReadOnlyDictionary<string, string>? Literals)> Overrides =
        new(StringComparer.Ordinal)
        {
            ["bed.create"] = ("hms_beds", null),
            ["stock.receive"] = ("hms_stock_movements", null),
            ["stock.adjust"] = (
                "hms_stock_movements",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["movement_type"] = "adjustment" }),

            // ── A BRANCH MAY NOT GATE A VISIT IT CANNOT CHARGE FOR ──────────
            //
            // The cloud's open-a-visit form carries "Fee must be paid before the
            // doctor sees the patient", and it DEFAULTS TO TICKED, because in the
            // cloud ticking it raises the consultation's price on the visit's
            // bill in the same act. Nothing on this node can raise a bill —
            // visit.charge, pos.sell and cart.hold are all refused and there is
            // no bill.create — so a branch honouring that tick would produce a
            // patient refused the doctor and a cashier with no bill to take the
            // money against. Every other field on that form is written as sent;
            // this one is written as zero whatever arrives, so the declarative
            // path cannot create a gate this node could not open.
            //
            // THE GATE ITSELF IS NOT WEAKENED BY THIS. A visit gated in the cloud
            // arrives carrying fee_required with its bill, and both doors into a
            // consultation refuse it until the money is in — see
            // ConsultationFee and ScreenService.GateAsync.
            ["visit.open"] = (
                "hms_visits",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["fee_required"] = "0" }),
        };

    /// <summary>
    /// Actions this node refuses on principle, whatever its schema allows.
    /// </summary>
    /// <remarks>
    /// A BRANCH NODE NEVER HOLDS A CREDENTIAL. Signing in asks the cloud, every
    /// time, and no password hash, sync key or callback secret is ever written
    /// here — so a stolen branch computer is a stolen list of appointments and
    /// not a way into the hospital. These three would each write one, and the
    /// schema would happily take them, which is exactly why the refusal is
    /// stated here instead of left to whether a column happens to exist.
    /// </remarks>
    private static readonly Dictionary<string, string> Policy = new(StringComparer.Ordinal)
    {
        ["user.password"] = "passwords are set in the cloud; a branch node never stores one.",
        ["branch.sync-key"] = "the sync key is the cloud's to issue. A node that could mint one could impersonate a branch.",
        ["momo.provider-token"] = "the callback token is a shared secret and is issued in the cloud.",

        // A MERGE IS NOT A WRITE TO ONE ROW. Folding one patient into another
        // moves every record hanging off the duplicate — visits, bills, results,
        // admissions — onto the record being kept, in one transaction, and then
        // closes the duplicate. This engine writes one row, so planning it would
        // close a patient and leave their history pointing nowhere. The cloud
        // does it; the branch finds the pair and says who to merge.
        ["patient.merge"] = "a merge moves every record of one patient onto another, across dozens of tables "
            + "and in one transaction. This node writes one row at a time, so the merge is done in the cloud.",

        // ── THE TILL IS NOT OPENED, CLOSED OR EXTENDED FROM A BRANCH ────────
        //
        // All three of these were ALREADY refused before this entry existed,
        // and the reason the planner gave was true and misleading in equal
        // measure: "hms_shifts.shift_type cannot be left out and nothing on
        // this form supplies it". A cashier reading that would reasonably add a
        // "Day or night?" box to the form and expect it to work, and three
        // things would still be wrong:
        //
        //   shift_type     is NOT a question for the person opening the till.
        //                  It is arithmetic over `shift.day_start` and
        //                  `shift.night_start`, and the hard part is that a
        //                  night shift crossing midnight keeps the date it
        //                  STARTED — 02:00 on the 5th belongs to the night of
        //                  the 4th, and money filed under the 5th is money the
        //                  count cannot explain. The cloud has ShiftWindow for
        //                  exactly this; this node has nothing that needs it.
        //   close          is not an insert. It corrects the caller's own OPEN
        //                  shift, a row no path names, and it has to write
        //                  `expected_cash` — the cash taken across the shift's
        //                  span, which is a sum and not a field.
        //   extend         is likewise an update, to the shift its FORM names
        //                  rather than its path, and the new deadline is
        //                  counted from the end of the shift and not from now.
        //
        // This engine plans one row from one form, so none of the three is a
        // missing column. They are a till lifecycle, and they are refused HERE
        // because TillKeeper carries them out instead: ScreenService hands the
        // three to it before the planner is asked. hms_shifts is branch-owned
        // and pushed up, so the till is the branch's to keep, and a payment
        // planned here names the cashier's open till (ScreenWriter).
        ["shift.open"] = "which shift a moment belongs to is worked out from the hospital's day and night "
            + "start times, and a night shift keeps the date it started. The cloud opens the till.",
        ["shift.close"] = "closing a till counts the cash against what the shift took, which is a sum over "
            + "the whole shift rather than anything on this form. The cloud closes the till.",
        ["shift.extend"] = "an extension moves the deadline of a till that is already open, counted from the "
            + "end of its shift. This node writes new rows, not corrections to one a form names.",
    };

    private readonly Dictionary<string, WritePlan> _plans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _refused = new(StringComparer.Ordinal);

    public ActionPlanner(
        Declaration declaration,
        SchemaFacts schema)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(schema);

        foreach (var (key, action) in declaration.Actions)
        {
            try
            {
                _plans[key] = Plan(key, action, declaration, schema);
            }
            catch (NotSupportedException refusal)
            {
                _refused[key] = refusal.Message;
            }
        }
    }

    /// <summary>Every action this node can carry out.</summary>
    public IReadOnlyDictionary<string, WritePlan> Plans => _plans;

    /// <summary>Every action it cannot, and the reason for each.</summary>
    public IReadOnlyDictionary<string, string> Refused => _refused;

    /// <summary>Whether one action can be carried out here.</summary>
    public bool Supports(string key, out string? why)
    {
        if (_plans.ContainsKey(key))
        {
            why = null;

            return true;
        }

        why = _refused.TryGetValue(key, out var reason)
            ? reason
            : "this node does not know that action.";

        return false;
    }

    private static WritePlan Plan(
        string key,
        ActionSpec action,
        Declaration declaration,
        SchemaFacts schema)
    {
        if (Policy.TryGetValue(key, out var refusal))
        {
            throw new NotSupportedException(refusal);
        }

        // ONE ACTION, ONE TABLE — AND THE CLOUD SAYS WHICH ONES BREAK THAT.
        //
        // A field of type `rows` is a line-item grid: a purchase order's items,
        // a prescription's drugs, a journal's debits and credits. Writing those
        // means a header row AND a row per line, in one transaction, with totals
        // that have to agree. This engine writes one row.
        //
        // Planning it anyway is the dangerous option, not the generous one: the
        // header would be written and the lines silently dropped, leaving a
        // purchase order for nothing and a prescription with no drugs on it. A
        // greyed button that says why is a worse console and a safer hospital.
        //
        // A `file` field is the same argument for a CSV import.
        foreach (var group in action.Groups)
        {
            foreach (var field in group.Fields)
            {
                if (string.Equals(field.Type, "rows", StringComparison.Ordinal))
                {
                    throw new NotSupportedException(
                        $"'{action.Title}' enters {field.Label.ToLowerInvariant()} as a list, which "
                        + "writes several rows that have to agree with each other. Do this one in "
                        + "the cloud console.");
                }

                if (string.Equals(field.Type, "file", StringComparison.Ordinal))
                {
                    throw new NotSupportedException(
                        $"'{action.Title}' imports a file, and a branch node has no importer. "
                        + "Do this one in the cloud console.");
                }
            }
        }

        var segments = action.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tail = segments.Length > 0 ? Name(segments[^1]) : "";
        var tailIsArgument = segments.Length > 0 && segments[^1].StartsWith('{');
        var fields = Fields(action);

        // A PUT CORRECTS THE ROW THE PATH NAMES.
        if (string.Equals(action.Method, "PUT", StringComparison.Ordinal)
            || string.Equals(action.Method, "PATCH", StringComparison.Ordinal))
        {
            var table = Table(key, action, declaration, schema);

            return new WritePlan(
                key, table, WriteOp.Update, null, Keep(fields, schema.Columns(table)),
                Empty, Empty, Array.Empty<string>());
        }

        // A DELETE VOIDS IT. Nothing on this node deletes a clinical row.
        if (string.Equals(action.Method, "DELETE", StringComparison.Ordinal))
        {
            var table = Table(key, action, declaration, schema);

            return new WritePlan(
                key, table, WriteOp.Void, null, Array.Empty<string>(),
                VoidStamps(schema.Columns(table)), Empty, Array.Empty<string>());
        }

        // A POST ending in an argument, or carrying none at all, makes a row.
        if (tailIsArgument || !segments.Any(s => s.StartsWith('{')))
        {
            var table = Table(key, action, declaration, schema);
            var kept = Keep(fields, schema.Columns(table));

            var fill = Fill(key, table, schema, kept, null, out var mandatory);

            return new WritePlan(
                key, table, WriteOp.Insert, null, kept, Empty, fill, mandatory);
        }

        // A POST ending in a VERB moves the row the path names.
        if (Voids.Contains(tail))
        {
            var table = Table(key, action, declaration, schema);

            return new WritePlan(
                key, table, WriteOp.Void, null, Array.Empty<string>(),
                VoidStamps(schema.Columns(table)), Empty, Array.Empty<string>());
        }

        if (Flags.TryGetValue(tail, out var flag))
        {
            var table = Table(key, action, declaration, schema);

            if (!schema.Columns(table).Contains(flag.Column))
            {
                throw new NotSupportedException(
                    $"'{tail}' would set {table}.{flag.Column}, which this branch's schema does not have.");
            }

            return new WritePlan(
                key,
                table,
                WriteOp.Transition,
                null,
                Array.Empty<string>(),
                new Dictionary<string, StampValue>(StringComparer.Ordinal)
                {
                    [flag.Column] = new(StampKind.Literal, flag.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                },
                Empty,
                Array.Empty<string>());
        }

        if (Verbs.TryGetValue(tail, out var move))
        {
            var table = Table(key, action, declaration, schema);

            return new WritePlan(
                key,
                table,
                WriteOp.Transition,
                null,
                Keep(fields, schema.Columns(table)),
                MoveStamps(move, schema.Columns(table), fields),
                Empty,
                Array.Empty<string>());
        }

        // A POST ending in a NOUN makes a child row under the one the path names.
        return Child(key, action, segments, fields, schema);
    }

    /// <summary>
    /// A child insert: find the table the tail names and the column that points
    /// back at the parent, and refuse if either is absent.
    /// </summary>
    private static WritePlan Child(
        string key,
        ActionSpec action,
        string[] segments,
        IReadOnlyList<string> fields,
        SchemaFacts schema)
    {
        var tail = Name(segments[^1]);
        var aliased = Aliases.TryGetValue(tail, out var alias) ? alias : (Table: null, Parent: (string?)null);
        var table = aliased.Table ?? Guess(tail, schema)
            ?? throw new NotSupportedException(
                $"'{action.Path}' would write a '{tail}' record, and this branch's "
                + "schema has no table by that name.");

        // The resource before the {id} is the parent — /visits/{id}/vitals hangs
        // the vitals off a visit, so the column is `visit_id`.
        var parentIndex = Array.FindIndex(segments, s => s.StartsWith('{'));
        var parent = aliased.Parent
            ?? (parentIndex > 0 ? Singular(Name(segments[parentIndex - 1])) + "_id" : null);

        if (parent is null || !schema.Columns(table).Contains(parent))
        {
            throw new NotSupportedException(
                $"'{action.Path}' would hang a row off {table}.{parent ?? "?"}, "
                + "and that column is not in this branch's schema.");
        }

        var kept = Keep(fields, schema.Columns(table));

        var fill = Fill(key, table, schema, kept, parent, out var mandatory);

        return new WritePlan(
            key, table, WriteOp.InsertChild, parent, kept, Empty, fill, mandatory);
    }


    /// <summary>
    /// The columns a row cannot be written without, that no field supplies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A FORM SAYS WHAT A CLERK TYPES, NOT WHAT A TABLE INSISTS ON.
    /// <c>hms_notices.posted_at</c> is NOT NULL with no default and no form asks
    /// for it, because on the cloud a service fills it. Here, two kinds can be
    /// filled honestly: a time (<c>_at</c>, <c>_on</c>) is the moment of the
    /// write, and an actor (<c>_by</c>) is the person doing it. Both are facts
    /// this node holds, not values it invents.
    /// </para>
    /// <para>
    /// ANYTHING ELSE REFUSES THE ACTION, HERE, AT STARTUP. A required
    /// <c>payment_terms_days</c> is a business decision and guessing zero would
    /// put a number nobody chose onto a supplier's account. Better the console
    /// greys the button and names the column than a clerk fills a form and meets
    /// a constraint error — or worse, does not.
    /// </para>
    /// </remarks>
    private static IReadOnlyDictionary<string, StampValue> Fill(
        string key,
        string table,
        SchemaFacts schema,
        IReadOnlyList<string> fields,
        string? parent,
        out IReadOnlyCollection<string> mandatory)
    {
        var fill = new Dictionary<string, StampValue>(StringComparer.Ordinal);
        var needed = new HashSet<string>(StringComparer.Ordinal);

        mandatory = needed;

        if (Overrides.TryGetValue(key, out var over) && over.Literals is { } literals)
        {
            foreach (var (column, value) in literals)
            {
                if (schema.Has(table, column))
                {
                    fill[column] = new StampValue(StampKind.Literal, value);
                }
            }
        }

        foreach (var column in schema.Required(table))
        {
            if (column is "id" or "branch_id" or "rev" or "device_id" or "is_voided"
                || column is "created_at" or "created_by" or "updated_at" or "updated_by"
                || string.Equals(column, parent, StringComparison.Ordinal)
                || fill.ContainsKey(column))
            {
                continue;
            }

            // THE FORM ASKS FOR IT, SO THE FORM MUST GET IT. A field the cloud
            // did not mark required but the table cannot do without is refused
            // here, by name, while the clerk is still at the desk — not at the
            // INSERT, as a constraint error with no field attached to it.
            if (fields.Contains(column))
            {
                needed.Add(column);

                continue;
            }

            if (column.EndsWith("_at", StringComparison.Ordinal)
                || column.EndsWith("_on", StringComparison.Ordinal))
            {
                fill[column] = new StampValue(StampKind.Now, null);

                continue;
            }

            if (column.EndsWith("_by", StringComparison.Ordinal) || column == "user_id")
            {
                fill[column] = new StampValue(StampKind.User, null);

                continue;
            }

            // A DOCUMENT NUMBER COMES FROM THIS BRANCH'S OWN COUNTER. That is
            // the whole reason the counters do not synchronise: a receipt can be
            // numbered with the line down, and the number carries the branch
            // code so two offline branches cannot collide.
            if (NumberSequence.Documents.TryGetValue(column, out var document))
            {
                fill[column] = new StampValue(StampKind.Number, document.Kind);

                continue;
            }

            if (Reference(column, table, schema, fields, parent) is { } copy)
            {
                fill[column] = new StampValue(StampKind.Copy, null, copy);

                continue;
            }

            throw new NotSupportedException(
                $"{table}.{column} cannot be left out and nothing on this form supplies it, "
                + "so the record would be refused by the database.");
        }

        return fill;
    }


    /// <summary>
    /// A required id that another row on the way in already knows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>POST /visits/{id}/lab-orders</c> carries the visit and the lab order
    /// table also insists on the patient. The visit row holds it. So the value
    /// is READ, from the row the path or the form already named, rather than
    /// asked for a second time or guessed.
    /// </para>
    /// <para>
    /// THE SOURCE MUST BE SOMETHING THIS ACTION ALREADY CARRIES — the parent id
    /// in the path, or an <c>_id</c> field on the form. Nothing else is
    /// considered, so there is no route by which a column gets filled from a row
    /// the clerk never chose. The parent is tried first: it is the record the
    /// path is about.
    /// </para>
    /// </remarks>
    private static Copy? Reference(
        string column,
        string table,
        SchemaFacts schema,
        IReadOnlyList<string> fields,
        string? parent)
    {
        if (!column.EndsWith("_id", StringComparison.Ordinal))
        {
            return null;
        }

        var sources = new List<string>();

        if (parent is not null)
        {
            sources.Add(parent);
        }

        sources.AddRange(fields.Where(f => f.EndsWith("_id", StringComparison.Ordinal)));

        foreach (var via in sources)
        {
            if (string.Equals(via, column, StringComparison.Ordinal))
            {
                continue;
            }

            var source = Guess(via[..^3], schema);

            // The source has to BE a table on this node and has to hold the
            // column being filled. Either way round, a miss is a miss and the
            // next candidate is tried rather than a column invented.
            if (source is null || source == table || !schema.Has(source, column))
            {
                continue;
            }

            return new Copy(source, column, via);
        }

        return null;
    }

    private static string Table(
        string key,
        ActionSpec action,
        Declaration declaration,
        SchemaFacts schema)
    {
        if (Overrides.TryGetValue(key, out var over))
        {
            if (!schema.Has(over.Table))
            {
                throw new NotSupportedException(
                    $"'{key}' writes {over.Table}, which this branch's schema does not have.");
            }

            return over.Table;
        }

        if (action.Screen is { } screen)
        {
            if (declaration.Queries.TryGetValue(screen, out var spec) && schema.Has(spec.Table))
            {
                return spec.Table;
            }

            // A shift, the settings row and the DHIS2 connection are shown as
            // FACTS rather than lists, so they have no query spec — but the
            // console writes to all three.
            if (declaration.ActionTables.TryGetValue(screen, out var named) && schema.Has(named))
            {
                return named;
            }
        }

        throw new NotSupportedException(
            $"'{key}' belongs to the screen '{action.Screen ?? "(none)"}', which has no "
            + "table on this node, so there is nowhere to write it.");
    }

    private static Dictionary<string, StampValue> VoidStamps(IReadOnlyCollection<string> columns)
    {
        var stamps = new Dictionary<string, StampValue>(StringComparer.Ordinal)
        {
            ["is_voided"] = new(StampKind.Literal, "1"),
        };

        Add(stamps, columns, "voided_at", new StampValue(StampKind.Now, null));
        Add(stamps, columns, "voided_by", new StampValue(StampKind.User, null));
        Add(stamps, columns, "void_reason", new StampValue(StampKind.Field, "reason"));

        return stamps;
    }

    private static Dictionary<string, StampValue> MoveStamps(
        Transition move,
        IReadOnlyCollection<string> columns,
        IReadOnlyList<string> fields)
    {
        var stamps = new Dictionary<string, StampValue>(StringComparer.Ordinal);

        // THE FORM WINS OVER THE PATTERN. `visit.move` and `theatre.advance`
        // both end in `/status` and both carry the new status as a field; a
        // pattern that overwrote it with a word from the URL would move every
        // visit to the same queue.
        if (move.Status is { } status && columns.Contains("status") && !fields.Contains("status"))
        {
            stamps["status"] = new StampValue(StampKind.Literal, status);
        }

        if (move.At is { } at)
        {
            Add(stamps, columns, at, new StampValue(StampKind.Now, null));
        }

        if (move.By is { } by)
        {
            Add(stamps, columns, by, new StampValue(StampKind.User, null));
        }

        if (move.Reason is { } reason)
        {
            Add(stamps, columns, reason, new StampValue(StampKind.Field, "reason"));
        }

        return stamps;
    }

    private static void Add(
        Dictionary<string, StampValue> stamps,
        IReadOnlyCollection<string> columns,
        string column,
        StampValue value)
    {
        if (columns.Contains(column))
        {
            stamps[column] = value;
        }
    }

    /// <summary>
    /// The form's fields, minus the ones that only carry the path's arguments.
    /// </summary>
    private static IReadOnlyList<string> Fields(ActionSpec action) =>
        action.Groups
            .SelectMany(g => g.Fields)
            .Where(f => !f.ArgsOnly)
            .Select(f => f.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Only the fields that are columns of the target table.
    /// </summary>
    /// <remarks>
    /// A form often collects more than one table holds — a POS sale carries the
    /// lines as well as the sale. Those are dropped here rather than written to
    /// a column that does not exist, and the action is still offered for the
    /// part it CAN do only when that part is the whole of it; where it is not,
    /// the write engine refuses on arrival rather than saving half a record.
    /// </remarks>
    private static IReadOnlyList<string> Keep(
        IReadOnlyList<string> fields,
        IReadOnlyCollection<string> columns) =>
        fields.Where(columns.Contains).ToList();

    private static string Name(string segment) =>
        segment.StartsWith('{')
            ? segment.Trim('{', '}').Split(':')[0]
            : segment;

    private static string Singular(string word)
    {
        var stem = word switch
        {
            // English plurals the mechanical rule gets wrong, and each of these
            // is a real table on this node, so the rule has to know them.
            "batches" => "batch",
            "diagnoses" => "diagnosis",
            "pregnancies" => "pregnancy",
            "deliveries" => "delivery",
            "modalities" => "modality",
            "crossmatches" => "crossmatch",
            "theatres" => "theatre",
            "operation-notes" => "operation_note",
            _ => word.EndsWith('s') ? word[..^1] : word,
        };

        // `/accounting/vendor-bills/{id}/pay` gives "vendor-bill"; the column is
        // `vendor_bill_id`. Without this the lookup fails and a perfectly good
        // action is reported unsupported for a punctuation mark.
        return stem.Replace('-', '_');
    }

    private static string? Guess(
        string tail,
        SchemaFacts schema)
    {
        var stem = tail.Replace('-', '_');

        foreach (var candidate in new[] { "hms_" + stem, "hms_" + stem + "s", "hms_" + Depluralise(stem) })
        {
            if (schema.Has(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string Depluralise(string stem) =>
        stem.EndsWith('s') ? stem[..^1] : stem;

    private static readonly IReadOnlyDictionary<string, StampValue> Empty =
        new Dictionary<string, StampValue>(StringComparer.Ordinal);

    private sealed record Transition(string? Status, string? At, string? By, string? Reason);
}
