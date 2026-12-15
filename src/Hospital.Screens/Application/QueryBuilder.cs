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
/// rather than written into each of the seventy-six specs, because a spec that
/// forgot either would read another branch's patients or resurrect a cancelled
/// record, and seventy-six chances to forget is not a safe design. A caller that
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

        var sql = new StringBuilder("SELECT COUNT(*) FROM \"")
            .Append(spec.Table)
            .Append("\" AS t")
            .Append(Conditions(spec, search, includeVoided, hasVoidedColumn, parameters));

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
    /// Two of the seventy-six screens need the signed-in person to answer a
    /// column — whether a message has been read is a fact about a READER, not
    /// about the message. The rest do not, and Microsoft.Data.Sqlite refuses a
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

                sql.Append("t.\"").Append(spec.Search[i]).Append("\" LIKE :q");
            }

            sql.Append(')');
            parameters["q"] = "%" + search.Trim() + "%";
        }

        return sql.ToString();
    }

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
        var column = parts.Length > 0 ? parts[0] : "created_at";
        var descending = parts.Length > 1
            && string.Equals(parts[1], "desc", StringComparison.OrdinalIgnoreCase);

        return "\"" + column + "\"" + (descending ? " DESC" : " ASC");
    }
}
