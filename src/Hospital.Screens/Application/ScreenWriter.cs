using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Carries out one of the console's actions against the branch database.
/// </summary>
/// <remarks>
/// <para>
/// EVERY WRITE GOES THROUGH <see cref="UnitOfWork"/>, so every row this engine
/// creates or changes carries the branch, the device, the revision and the
/// timestamps the sync needs. A row written without them would reach the cloud
/// as a row from nowhere and be refused — hours later, with the clerk long gone.
/// </para>
/// <para>
/// NOTHING IS DELETED. A <see cref="WriteOp.Void"/> sets <c>is_voided</c> and
/// records who and why. "Where did that record go" is a question with an answer
/// at a reception desk, and a cancelled visit is still a visit that happened.
/// </para>
/// </remarks>
public sealed class ScreenWriter
{
    private readonly IDatabasePort _db;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly ActionPlanner _planner;
    private readonly NumberSequence _numbers;
    private readonly string _branchId;
    private readonly string _branchCode;

    /// <summary>The till: opening, closing and extending a cashier's shift.</summary>
    public TillKeeper Till { get; }

    public ScreenWriter(
        IDatabasePort db,
        UnitOfWork work,
        AuditTrail audit,
        ActionPlanner planner,
        NumberSequence numbers,
        string branchId,
        string branchCode,
        TimeProvider? time = null)
    {
        _db = db;
        _work = work;
        _audit = audit;
        _planner = planner;
        _numbers = numbers;
        _branchId = branchId;
        _branchCode = branchCode;
        Till = new TillKeeper(db, work, audit, branchId, time);
    }

    public async Task<string> ExecuteAsync(
        ActionSpec action,
        WritePlan plan,
        string? id,
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(values);

        if (plan.Op != WriteOp.Insert && string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException(
                $"'{action.Key}' acts on one record and no id was given.", nameof(id));
        }

        // THE TILL, BEFORE THE TRANSACTION. Money taken names the cashier's open
        // till, as it does in the cloud; a payment with none is refused here,
        // with the reason, rather than written where no count can find it.
        // MONEY AGAINST A BILL FOLLOWS THE CLOUD'S RULES: no overpaying, the
        // cash handed over covers the amount, and the payment says who took it
        // and what change was given. Checked before the till, as the cloud does.
        var paysBill = string.Equals(plan.Table, "hms_payments", StringComparison.Ordinal)
            && plan.Op == WriteOp.InsertChild
            && string.Equals(plan.ParentColumn, "bill_id", StringComparison.Ordinal);

        var payment = paysBill
            ? await BillPayments.CheckAsync(_db, _branchId, id!, values, caller.UserId, cancellationToken)
                .ConfigureAwait(false)
            : null;

        var tillColumns = plan.Op is WriteOp.Insert or WriteOp.InsertChild
            ? await TillColumnsAsync(plan.Table, values, caller, cancellationToken).ConfigureAwait(false)
            : null;

        if (payment is not null)
        {
            foreach (var (column, value) in tillColumns ?? new Dictionary<string, object?>())
            {
                payment[column] = value;
            }

            tillColumns = payment;
        }

        var written = await _work.WriteAsync(
                caller.UserId,
                async stamp =>
                {
                    // The row has to exist, and has to be THIS branch's, before
                    // anything is changed. Without this check an id from another
                    // branch would update nothing and report success.
                    if (plan.Op != WriteOp.Insert && plan.Op != WriteOp.InsertChild)
                    {
                        await EnsureHereAsync(plan.Table, id!, cancellationToken).ConfigureAwait(false);
                    }

                    var result = plan.Op switch
                    {
                        WriteOp.Insert => await InsertAsync(plan, null, null, values, stamp, cancellationToken, tillColumns)
                            .ConfigureAwait(false),
                        WriteOp.InsertChild => await InsertAsync(
                                plan, plan.ParentColumn, id, values, stamp, cancellationToken, tillColumns)
                            .ConfigureAwait(false),
                        _ => await ChangeAsync(plan, id!, values, stamp, cancellationToken).ConfigureAwait(false),
                    };

                    // THE BILL'S TOTALS MOVE WITH ITS MONEY, in the same
                    // transaction: a payment taken or voided recalculates the
                    // bill it belongs to, the cloud's way.
                    if (string.Equals(plan.Table, "hms_payments", StringComparison.Ordinal))
                    {
                        var billId = paysBill
                            ? id
                            : await BillPayments.BillOfAsync(_db, result, cancellationToken).ConfigureAwait(false);

                        if (!string.IsNullOrEmpty(billId))
                        {
                            await BillPayments.RecalculateAsync(_db, _branchId, billId, stamp, cancellationToken)
                                .ConfigureAwait(false);
                        }
                    }

                    return result;
                },
                cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
                action.Key,
                plan.Table,
                written,
                caller.UserId,
                caller.Username,
                Trace(action, plan, values),
                ip: null,
                cancellationToken)
            .ConfigureAwait(false);

        return written;
    }

    private async Task<string> InsertAsync(
        WritePlan plan,
        string? parentColumn,
        string? parentId,
        IReadOnlyDictionary<string, object?> values,
        WriteStamp stamp,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, object?>? tillColumns = null)
    {
        var id = UnitOfWork.NewId();
        var row = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = id };

        foreach (var (column, value) in stamp.InsertColumns())
        {
            row[column] = value;
        }

        if (parentColumn is not null)
        {
            row[parentColumn] = parentId;
        }

        // ONLY WHAT WAS SENT, on an insert as much as on an update. Writing
        // NULL for a field nobody filled in does not leave the column alone: it
        // OVERRIDES the column's own default, so `is_pinned INTEGER NOT NULL
        // DEFAULT 0` becomes a NOT NULL violation on a notice nobody pinned.
        foreach (var field in plan.Fields)
        {
            if (values.TryGetValue(field, out var value) && value is not null)
            {
                row[field] = value;
            }
        }

        foreach (var (column, value) in plan.Stamps)
        {
            row[column] = Resolve(value, stamp, values);
        }

        // WHAT THE TABLE INSISTS ON AND THE FORM NEVER ASKED FOR. The planner
        // worked these out against the live schema at startup and would have
        // refused the action outright if any of them were not derivable, so by
        // the time a row is being built there is nothing left to guess.
        foreach (var (column, value) in plan.Fill)
        {
            row[column] = value.Kind switch
            {
                // INSIDE THE SAME TRANSACTION AS THE ROW THAT USES IT, which is
                // what NumberSequence asks of its callers: a number taken and
                // then rolled back is a gap in the receipt book, and a gap in a
                // receipt book is a question an auditor asks.
                StampKind.Number => await _numbers
                    .NextAsync(_branchId, _branchCode, value.Text!, cancellationToken)
                    .ConfigureAwait(false),
                StampKind.Copy => await CopyAsync(
                        value.From!, parentColumn, parentId, row, values, cancellationToken)
                    .ConfigureAwait(false),
                _ => Resolve(value, stamp, values),
            };
        }

        // A value the plan itself set is kept; the till only fills what is empty.
        if (tillColumns is not null)
        {
            foreach (var (column, value) in tillColumns)
            {
                if (!row.TryGetValue(column, out var already) || already is null or string { Length: 0 })
                {
                    row[column] = value;
                }
            }
        }

        var columns = row.Keys.ToList();

        var sql = new StringBuilder("INSERT INTO \"").Append(plan.Table).Append("\" (")
            .Append(string.Join(", ", columns.Select(c => '"' + c + '"')))
            .Append(") VALUES (")
            .Append(string.Join(", ", columns.Select(c => ':' + c)))
            .Append(')');

        await _db.ExecuteAsync(sql.ToString(), row, cancellationToken).ConfigureAwait(false);

        return id;
    }

    private async Task<string> ChangeAsync(
        WritePlan plan,
        string id,
        IReadOnlyDictionary<string, object?> values,
        WriteStamp stamp,
        CancellationToken cancellationToken)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var (column, value) in stamp.UpdateColumns())
        {
            row[column] = value;
        }

        // ONLY WHAT WAS SENT. An update form leaves blank what it does not mean
        // to change, so writing every declared field would blank a patient's
        // phone number because this particular correction was about their name.
        foreach (var field in plan.Fields)
        {
            if (values.TryGetValue(field, out var value))
            {
                row[field] = value;
            }
        }

        foreach (var (column, value) in plan.Stamps)
        {
            row[column] = Resolve(value, stamp, values);
        }

        if (row.Count == stamp.UpdateColumns().Count)
        {
            throw new ArgumentException(
                "nothing was sent to change, so nothing was written.", nameof(values));
        }

        var sql = new StringBuilder("UPDATE \"").Append(plan.Table).Append("\" SET ")
            .Append(string.Join(", ", row.Keys.Select(c => '"' + c + "\" = :" + c)))
            .Append(" WHERE id = :id AND branch_id = :branch");

        row["id"] = id;
        row["branch"] = _branchId;

        await _db.ExecuteAsync(sql.ToString(), row, cancellationToken).ConfigureAwait(false);

        return id;
    }

    /// <summary>
    /// Read one column off the row this write already names.
    /// </summary>
    /// <remarks>
    /// THE SOURCE ROW HAS TO BE THIS BRANCH'S TOO. Without the branch in the
    /// WHERE clause a clerk could hang a lab order off a sibling branch's visit
    /// by pasting its id, and the order would reach the cloud attached to a
    /// patient this branch never saw.
    /// </remarks>
    /// <summary>
    /// The till columns an insert into this table carries, the cloud's way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A PAYMENT MUST NAME AN OPEN TILL: the cloud's BillingService refuses
    /// "Open your shift before taking any money", and so does this node.
    /// </para>
    /// <para>
    /// A bill, a held cart and a mobile-money collection name the till when
    /// there is one and are not refused without it — in the cloud those are
    /// raised by clinical staff as often as by a cashier.
    /// </para>
    /// <para>
    /// An expense comes out of the drawer only when "Paid out of my till" is
    /// ticked, and then it needs a till to come out of.
    /// </para>
    /// </remarks>
    private async Task<IReadOnlyDictionary<string, object?>?> TillColumnsAsync(
        string table,
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken)
    {
        switch (table)
        {
            case "hms_payments":
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["shift_id"] = await Till.RequireOpenAsync(caller.UserId, "taking any money", cancellationToken)
                        .ConfigureAwait(false),
                };

            case "hms_bills" or "hms_pos_carts" or "hms_momo_transactions":
                var open = await Till.OpenShiftIdAsync(caller.UserId, cancellationToken).ConfigureAwait(false);

                return open is null
                    ? null
                    : new Dictionary<string, object?>(StringComparer.Ordinal) { ["shift_id"] = open };

            case "hms_expenses" when Ticked(values, "paid_from_shift"):
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["paid_from_shift_id"] = await Till
                        .RequireOpenAsync(caller.UserId, "paying an expense out of the drawer", cancellationToken)
                        .ConfigureAwait(false),
                };

            default:
                return null;
        }
    }

    private static bool Ticked(IReadOnlyDictionary<string, object?> values, string name) =>
        values.TryGetValue(name, out var value) && value switch
        {
            null => false,
            bool flag => flag,
            long whole => whole != 0,
            int small => small != 0,
            string text => text is "1" or "true" or "on" or "yes",
            _ => false,
        };

    private async Task<object?> CopyAsync(
        Copy copy,
        string? parentColumn,
        string? parentId,
        IReadOnlyDictionary<string, object?> row,
        IReadOnlyDictionary<string, object?> values,
        CancellationToken cancellationToken)
    {
        var via = string.Equals(copy.Via, parentColumn, StringComparison.Ordinal)
            ? parentId
            : (values.TryGetValue(copy.Via, out var sent) ? sent : row.GetValueOrDefault(copy.Via))?.ToString();

        if (string.IsNullOrWhiteSpace(via))
        {
            throw new ArgumentException(
                $"{copy.Column} is read from the {copy.Via.Replace("_id", "")} and none was given.",
                nameof(values));
        }

        var found = await _db.QueryOneAsync(
                "SELECT \"" + copy.Column + "\" AS value FROM \"" + copy.Table + "\" "
                + "WHERE id = :id AND branch_id = :branch",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = via,
                    ["branch"] = _branchId,
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (found is null)
        {
            throw new KeyNotFoundException(
                $"the {copy.Via.Replace("_id", "")} this would be filed under is not on this node.");
        }

        return found["value"];
    }

    private async Task EnsureHereAsync(string table, string id, CancellationToken cancellationToken)
    {
        var found = await _db.ScalarAsync<long>(
                "SELECT COUNT(*) FROM \"" + table + "\" WHERE id = :id AND branch_id = :branch",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["branch"] = _branchId,
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (found == 0)
        {
            throw new KeyNotFoundException(
                "that record is not on this node. It may belong to another branch, "
                + "or it may not have reached here yet.");
        }
    }

    private static object? Resolve(
        StampValue value,
        WriteStamp stamp,
        IReadOnlyDictionary<string, object?> values) =>
        value.Kind switch
        {
            StampKind.Now => stamp.At,
            StampKind.User => stamp.UserId,
            StampKind.Field => value.Text is { } name && values.TryGetValue(name, out var sent) ? sent : null,
            _ => Literal(value.Text),
        };

    /// <summary>
    /// A pattern's literal, as the right type.
    /// </summary>
    /// <remarks>
    /// <c>is_voided</c> is an integer column and SQLite is forgiving enough to
    /// store the STRING "1" in it. It would then read back as "1" and compare
    /// unequal to 1, so a voided row would show in every list that filters on
    /// <c>is_voided = 0</c>.
    /// </remarks>
    private static object? Literal(string? text) =>
        text is not null && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : text;

    private static Dictionary<string, object?> Trace(
        ActionSpec action,
        WritePlan plan,
        IReadOnlyDictionary<string, object?> values)
    {
        var trace = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["op"] = plan.Op.ToString(),
            ["table"] = plan.Table,
            ["title"] = action.Title,
        };

        // THE FIELD NAMES, NOT THE VALUES. An audit line saying a patient's
        // phone was corrected is useful; one carrying the number puts the
        // patient's details in a second table that was never meant to hold them.
        var sent = plan.Fields.Where(values.ContainsKey).ToList();

        if (sent.Count > 0)
        {
            trace["fields"] = string.Join(", ", sent);
        }

        return trace;
    }
}
