using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// Turns a <see cref="QuerySpec"/> into SQL.
/// </summary>
/// <remarks>
/// <para>
/// NOTHING A CALLER SENDS BECOMES SQL TEXT. Every table name, column name and
/// expression here comes from <c>console-screens.json</c>, which is compiled
/// into the assembly; the only things a request contributes are a screen id,
/// which is used to LOOK UP a spec and is never written into the statement, and
/// values, which are bound. There is deliberately no overload that takes a
/// column name from outside, because that is the shape the first injection
/// always arrives in.
/// </para>
/// <para>
/// EVERY QUERY IS BRANCH-SCOPED AND SKIPS VOIDED ROWS. Both are added here
/// rather than written into each of the eighty-eight specs, because a spec that
/// forgot either would read another branch's patients or resurrect a cancelled
/// record, and eighty-eight chances to forget is not a safe design. A caller that
/// genuinely wants voided rows asks for them; it cannot ask for another branch.
/// </para>
/// </remarks>
internal static class QueryBuilder
{
    /// <summary>The most rows one page may carry, whatever the caller asks for.</summary>
    internal const int MaxPageSize = 200;

    internal const int DefaultPageSize = 50;

    internal static (string Sql, Dictionary<string, object?> Parameters) List(
        QuerySpec spec,
        string branchId,
        string? userId,
        string? search,
        int page,
        int size,
        bool includeVoided,
        bool hasVoidedColumn)
    {
        var t = spec.Table;
        var sql = new StringBuilder("SELECT ").Append(Projection(spec));

        sql.Append(" FROM \"").Append(t).Append("\" AS t");

        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["branch"] = branchId,
        };

        sql.Append(Conditions(spec, search, includeVoided, hasVoidedColumn, parameters));
        sql.Append(Grouping(spec));

        if (!string.IsNullOrWhiteSpace(spec.Order))
        {
            sql.Append(" ORDER BY t.").Append(Order(spec.Order!));
        }

        size = Math.Clamp(size <= 0 ? DefaultPageSize : size, 1, MaxPageSize);
        page = Math.Max(page, 1);

        sql.Append(" LIMIT ").Append(size.ToString(CultureInfo.InvariantCulture))
           .Append(" OFFSET ").Append(((page - 1) * size).ToString(CultureInfo.InvariantCulture));

        return Bound(sql.ToString(), parameters, userId);
    }

    internal static (string Sql, Dictionary<string, object?> Parameters) Count(
        QuerySpec spec,
        string branchId,
        string? userId,
        string? search,
        bool includeVoided,
        bool hasVoidedColumn)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["branch"] = branchId,
        };

        // A GROUPED SCREEN COUNTS GROUPS. `SELECT COUNT(*) ... GROUP BY x`
        // answers one row PER GROUP, so QueryOne would read the first group's
        // size as the total and the pager would offer one page of fifty when
        // there are two hundred facilities. Wrapping it is the whole fix.
        var grouping = Grouping(spec);

        var sql = new StringBuilder("SELECT COUNT(*) FROM ")
            .Append(grouping.Length > 0 ? "(SELECT 1 FROM \"" : "\"")
            .Append(spec.Table)
            .Append("\" AS t")
            .Append(Conditions(spec, search, includeVoided, hasVoidedColumn, parameters))
            .Append(grouping);

        if (grouping.Length > 0)
        {
            sql.Append(')');
        }

        return Bound(sql.ToString(), parameters, userId);
    }

    /// <summary>
    /// A panel's rows: a list, narrowed to one parent record.
    /// </summary>
    /// <remarks>
    /// THE PARENT COLUMN IS BOUND, NEVER PASTED. It comes from
    /// console-screens.json rather than from a request, but a builder that
    /// concatenates an identifier is a habit worth not having — so the column
    /// NAME is quoted into the statement and its VALUE is a parameter, which is
    /// the same shape every other statement here has.
    /// </remarks>
    internal static (string Sql, Dictionary<string, object?> Parameters) Panel(
        PanelSpec panel,
        string branchId,
        string parentId,
        int rows,
        bool hasVoidedColumn)
    {
        var spec = panel.Query;

        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["branch"] = branchId,
            ["parent"] = parentId,
        };

        var sql = new StringBuilder("SELECT ").Append(Projection(spec))
            .Append(" FROM \"").Append(spec.Table).Append("\" AS t")
            .Append(Conditions(spec, search: null, includeVoided: false, hasVoidedColumn, parameters))
            .Append(" AND t.\"").Append(panel.Parent).Append("\" = :parent");

        if (!string.IsNullOrWhiteSpace(spec.Order))
        {
            sql.Append(" ORDER BY t.").Append(Order(spec.Order!));
        }

        sql.Append(" LIMIT ").Append(Math.Clamp(rows, 1, MaxPageSize).ToString(CultureInfo.InvariantCulture));

        return Bound(sql.ToString(), parameters, userId: null);
    }

    internal static (string Sql, Dictionary<string, object?> Parameters) One(
        QuerySpec spec,
        string branchId,
        string? userId,
        string id)
    {
        var sql = new StringBuilder("SELECT ").Append(Projection(spec))
            .Append(" FROM \"").Append(spec.Table).Append("\" AS t")
            .Append(" WHERE t.branch_id = :branch AND t.id = :id LIMIT 1");

        return Bound(
            sql.ToString(),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["branch"] = branchId,
                ["id"] = id,
            },
            userId);
    }


    /// <summary>
    /// Binds <c>:user</c> only when the statement actually names it.
    /// </summary>
    /// <remarks>
    /// Three of the eighty-eight screens need the signed-in person to answer a
    /// column or to narrow the rows — whether a message has been read is a fact
    /// about a READER and not about the message, "sent" means what THIS person
    /// sent, and an alert is addressed to a person or to a role they hold. The
    /// rest do not, and Microsoft.Data.Sqlite refuses a
    /// parameter the statement never mentions, so binding it unconditionally
    /// would break every other screen to serve those two.
    /// </remarks>
    private static (string Sql, Dictionary<string, object?> Parameters) Bound(
        string sql,
        Dictionary<string, object?> parameters,
        string? userId)
    {
        if (sql.Contains(":user", StringComparison.Ordinal))
        {
            parameters["user"] = userId;
        }

        return (sql, parameters);
    }

    /// <summary>
    /// <c>t.*</c> plus one expression per derived column.
    /// </summary>
    /// <remarks>
    /// The star is deliberate. A row carries whatever its table holds, so a
    /// column added by a cloud migration and synced down is visible on the
    /// detail screen the day it arrives, without this file being touched. The
    /// cost is sending columns no screen reads, which on a page of fifty rows of
    /// a branch database is not a cost worth a maintenance burden.
    /// </remarks>
    private static string Projection(QuerySpec spec)
    {
        var sql = new StringBuilder("t.*");

        foreach (var (name, derived) in spec.Columns)
        {
            sql.Append(", ").Append(Expression(spec.Table, derived))
               .Append(" AS \"").Append(name).Append('"');
        }

        return sql.ToString();
    }

    private static string Expression(string table, Derived derived)
    {
        if (derived.Alias is { } alias)
        {
            return "t.\"" + alias + "\"";
        }

        if (derived.Join is { } join)
        {
            // A CORRELATED SUBQUERY, NOT A JOIN. A left join would multiply the
            // row when the far side has more than one match, and a list that
            // silently shows a patient twice because of a data fault is worse
            // than one that is a shade slower. Every `via` column is indexed.
            return "(SELECT j.\"" + join.Column + "\" FROM \"" + join.Table + "\" AS j"
                   + " WHERE j.id = t.\"" + join.Via + "\")";
        }

        return derived.Expr?.Replace("{t}", "t", StringComparison.Ordinal) ?? "NULL";
    }

    private static string Conditions(
        QuerySpec spec,
        string? search,
        bool includeVoided,
        bool hasVoidedColumn,
        Dictionary<string, object?> parameters)
    {
        var sql = new StringBuilder(" WHERE t.branch_id = :branch");

        // NOT EVERY TABLE CAN BE VOIDED. The audit log, the number sequences
        // and the sync cursor have no `is_voided`, because none of them is a
        // record a clerk can take back — an audit line that could be voided
        // would not be an audit line. Adding the filter blindly made the audit
        // screen answer an error instead of a page.
        if (!includeVoided && hasVoidedColumn)
        {
            sql.Append(" AND t.is_voided = 0");
        }

        if (!string.IsNullOrWhiteSpace(spec.Where))
        {
            sql.Append(" AND (").Append(spec.Where!.Replace("{t}", "t", StringComparison.Ordinal)).Append(')');
        }

        if (!string.IsNullOrWhiteSpace(search) && spec.Search.Count > 0)
        {
            sql.Append(" AND (");

            for (var i = 0; i < spec.Search.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(" OR ");
                }

                // A SEARCH NAME MAY BE A DERIVED COLUMN. The cloud finds a
                // bill by the VISIT NUMBER, which `hms_bills` does not hold —
                // it holds `visit_id`. Rather than a second grammar for that,
                // a name already declared in `columns` searches the expression
                // that column is built from, so the box matches exactly what
                // the row displays. Anything else is a column of the table, as
                // before, and `ScreenTests` runs every one of these statements
                // against the embedded schema, so a name that is neither fails
                // the build rather than a cashier's search.
                sql.Append(
                    spec.Columns.TryGetValue(spec.Search[i], out var derived)
                        ? Expression(spec.Table, derived)
                        : "t.\"" + spec.Search[i] + "\"");

                sql.Append(" LIKE :q");
            }

            sql.Append(')');
            parameters["q"] = "%" + search.Trim() + "%";
        }

        return sql.ToString();
    }

    /// <summary>
    /// A spec's GROUP BY, or nothing at all.
    /// </summary>
    /// <remarks>
    /// Reduced to a single column the same way <see cref="Order"/> is, and for
    /// the same reason: the clause comes from a file in the assembly, but a
    /// future edit to that file must not be able to turn it into a second
    /// statement however it is written.
    /// </remarks>
    private static string Grouping(QuerySpec spec) =>
        string.IsNullOrWhiteSpace(spec.Group)
            ? string.Empty
            : " GROUP BY t.\"" + First(spec.Group!) + '"';

    /// <summary>
    /// A spec's order clause, reduced to a column and a direction.
    /// </summary>
    /// <remarks>
    /// The spec is trusted, but not blindly: taking only the first token and a
    /// direction means a future edit to the JSON cannot turn the ORDER BY into a
    /// second statement, however it is written.
    /// </remarks>
    private static string Order(string order)
    {
        var parts = order.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var descending = parts.Length > 1
            && string.Equals(parts[1], "desc", StringComparison.OrdinalIgnoreCase);

        return "\"" + First(order) + "\"" + (descending ? " DESC" : " ASC");
    }

    /// <summary>The first word of a clause, which is the column it names.</summary>
    private static string First(string clause)
    {
        var parts = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return parts.Length > 0 ? parts[0] : "created_at";
    }
}
