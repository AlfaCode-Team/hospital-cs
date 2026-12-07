using System.Collections.Generic;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// One row, materialised away from the reader.
/// </summary>
/// <remarks>
/// MATERIALISED, NOT A CURSOR OVER THE READER. The adapter serialises access to
/// one connection, so a row that still needed the reader open would hold the
/// connection for as long as the caller held the row — and the caller is a
/// repository that may well query again while iterating. Copying the values out
/// costs a dictionary per row and removes a whole class of deadlock.
/// </remarks>
internal sealed class SqliteDataRow : IDataRow
{
    private readonly Dictionary<string, object?> _values;

    internal SqliteDataRow(Dictionary<string, object?> values) => _values = values;

    public object? this[string column] => _values.TryGetValue(column, out var value) ? value : null;

    public bool Has(string column) => _values.ContainsKey(column);

    public IReadOnlyCollection<string> Columns => _values.Keys;

    /// <summary>
    /// A column as <typeparamref name="T"/>, or <paramref name="fallback"/>.
    /// </summary>
    /// <remarks>
    /// SQLITE HAS FIVE STORAGE CLASSES AND THIS SCHEMA USES THREE OF THEM FOR
    /// THINGS C# CALLS BY OTHER NAMES. `is_voided` is INTEGER and wants to be a
    /// bool; `rev` is INTEGER and wants to be an int or a long depending on the
    /// caller; every timestamp is TEXT. So a plain cast is not enough and
    /// Convert.ChangeType is used for the value types — the alternative is every
    /// repository in the project carrying its own coercion, differently.
    /// </remarks>
    public T? Field<T>(string column, T? fallback = default)
    {
        if (!_values.TryGetValue(column, out var value) || value is null)
        {
            return fallback;
        }

        if (value is T direct)
        {
            return direct;
        }

        var target = typeof(T);
        var underlying = System.Nullable.GetUnderlyingType(target) ?? target;

        try
        {
            if (underlying == typeof(bool))
            {
                // "0"/"1" as well as 0/1: a row that came off the wire as JSON
                // and was written back can carry either.
                var asLong = System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);

                return (T)(object)(asLong != 0);
            }

            return (T)System.Convert.ChangeType(value, underlying, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (System.Exception)
        {
            // A fallback is what the caller asked for when the value will not
            // convert. Throwing here would turn a stray value in one column into
            // a failed page.
            return fallback;
        }
    }

    /// <summary>The row as a plain dictionary — what a sync push serialises.</summary>
    internal IReadOnlyDictionary<string, object?> Values => _values;
}
