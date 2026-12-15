using System;
using System.Collections.Generic;

namespace Hospital.Screens.Application;

/// <summary>
/// The branch schema, as one named thing the container can bind.
/// </summary>
/// <remarks>
/// A bare dictionary cannot be registered as a binding without claiming every
/// dictionary of that shape in the container, so it is wrapped. Read once, at
/// startup: the schema is applied before this and cannot change while the
/// process lives.
/// </remarks>
public sealed class SchemaFacts
{
    private readonly IReadOnlyDictionary<string, TableFacts> _tables;

    public SchemaFacts(IReadOnlyDictionary<string, TableFacts> tables) => _tables = tables;

    /// <summary>Whether this branch has that table at all.</summary>
    public bool Has(string table) => _tables.ContainsKey(table);

    /// <summary>Whether that table has that column.</summary>
    public bool Has(string table, string column) =>
        _tables.TryGetValue(table, out var facts) && facts.Columns.Contains(column);

    /// <summary>Every column of that table, or nothing if this branch has no such table.</summary>
    public IReadOnlyCollection<string> Columns(string table) =>
        _tables.TryGetValue(table, out var facts) ? facts.Columns : Array.Empty<string>();

    /// <summary>The columns of that table that are NOT NULL with no default.</summary>
    public IReadOnlyCollection<string> Required(string table) =>
        _tables.TryGetValue(table, out var facts) ? facts.Required : Array.Empty<string>();
}
