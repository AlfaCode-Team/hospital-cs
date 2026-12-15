using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Screens.Application;

/// <summary>
/// What this branch database actually has: its tables, their columns, and which
/// of those columns a row cannot be written without.
/// </summary>
/// <remarks>
/// <para>
/// READ FROM THE DATABASE, NOT FROM THE SCHEMA FILE. They are normally the same,
/// and the one time they are not is the time that matters: a node upgraded to a
/// release that added columns, whose database has not caught up yet. Planning
/// against the file would offer writes to columns that are not there; planning
/// against the database offers only what this computer can honour tonight.
/// </para>
/// <para>
/// THE REQUIRED COLUMNS ARE WHY THIS READS MORE THAN NAMES. A form declares what
/// a clerk types, not what a table insists on — <c>hms_notices.posted_at</c> is
/// NOT NULL with no default and no form ever asks for it. Knowing that at
/// STARTUP is what lets the planner either fill it or refuse the action, rather
/// than finding out when a clerk presses Save.
/// </para>
/// </remarks>
public static class SchemaCatalogue
{
    public static async Task<SchemaFacts> ReadAsync(
        IDatabasePort db,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var facts = new Dictionary<string, TableFacts>(StringComparer.Ordinal);

        var tables = await db.QueryAsync(
                "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE 'hms\\_%' ESCAPE '\\'",
                parameters: null,
                cancellationToken)
            .ConfigureAwait(false);

        foreach (var table in tables)
        {
            var name = table.Field<string>("name");

            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            // pragma_table_info AS A TABLE-VALUED FUNCTION, so the name can be
            // bound rather than pasted. The names come from sqlite_master a line
            // above and could not carry anything a caller chose, but a query
            // builder that concatenates identifiers is a habit worth not having.
            var columns = await db.QueryAsync(
                    "SELECT name, \"notnull\", dflt_value FROM pragma_table_info(:table)",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["table"] = name },
                    cancellationToken)
                .ConfigureAwait(false);

            var all = new HashSet<string>(StringComparer.Ordinal);
            var required = new HashSet<string>(StringComparer.Ordinal);

            foreach (var column in columns)
            {
                var columnName = column.Field<string>("name");

                if (string.IsNullOrEmpty(columnName))
                {
                    continue;
                }

                all.Add(columnName);

                var notNull = column.Field<long>("notnull") != 0;
                var hasDefault = column["dflt_value"] is not null;

                if (notNull && !hasDefault)
                {
                    required.Add(columnName);
                }
            }

            facts[name] = new TableFacts(all, required);
        }

        return new SchemaFacts(facts);
    }
}

/// <summary>One table's columns, and the ones a write cannot leave out.</summary>
public sealed record TableFacts(
    IReadOnlyCollection<string> Columns,
    IReadOnlyCollection<string> Required);
