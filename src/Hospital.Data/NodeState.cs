using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// Small facts about THIS computer, kept in <c>node_state</c>.
/// </summary>
/// <remarks>
/// <para>
/// NOT <c>hms_settings</c>, AND THAT IS THE REASON THIS TYPE EXISTS. Settings
/// are owner-owned shared data: they are pushed up and pulled down, so a node
/// recording its own clock error there would publish it to the hospital as a
/// setting, and the next pull would hand every other branch this one's
/// stopwatch. A <c>node_</c> table cannot reach a push at all — see
/// <c>Schema/node-local.sql</c>.
/// </para>
/// <para>
/// There is no revision, no branch and no void on this table. Nothing
/// synchronises it, so a stamp would be decoration.
/// </para>
/// </remarks>
public sealed class NodeState
{
    /// <summary>
    /// How far this computer's clock is from the cloud's, in seconds.
    /// </summary>
    /// <remarks>
    /// Positive means this computer is AHEAD. Stored as a string like every
    /// other value in the table, parsed with the invariant culture — a machine
    /// set to a locale that writes "-3,5" must read back what it wrote.
    /// </remarks>
    public const string ClockSkewSeconds = "clock_skew_seconds";

    /// <summary>When the skew above was last measured.</summary>
    public const string ClockCheckedAt = "clock_checked_at";

    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public NodeState(IDatabasePort db, IClockPort clock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT value FROM node_state WHERE key = :key",
            new Dictionary<string, object?> { ["key"] = key },
            cancellationToken).ConfigureAwait(false);

        return row?.Field<string>("value");
    }

    public async Task<double?> NumberAsync(string key, CancellationToken cancellationToken = default)
    {
        var text = await GetAsync(key, cancellationToken).ConfigureAwait(false);

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public Task SetAsync(string key, string? value, CancellationToken cancellationToken = default) =>
        // ONE STATEMENT, NOT A SELECT-THEN-INSERT. Two sign-ins at the same
        // second would otherwise both see "absent" and both insert, and the
        // second would fail on the primary key — a failed sign-in caused by
        // bookkeeping.
        _db.ExecuteAsync(
            "INSERT INTO node_state (key, value, updated_at) VALUES (:key, :value, :now) "
            + "ON CONFLICT(key) DO UPDATE SET value = :value, updated_at = :now",
            new Dictionary<string, object?>
            {
                ["key"] = key,
                ["value"] = value,
                ["now"] = LocalStore.Stamp(_clock.UtcNow),
            },
            cancellationToken);

    public Task SetNumberAsync(string key, double value, CancellationToken cancellationToken = default) =>
        SetAsync(key, value.ToString("0.###", CultureInfo.InvariantCulture), cancellationToken);
}
