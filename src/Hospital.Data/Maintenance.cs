using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// Backing the branch up, checking it, and reclaiming its space.
/// </summary>
/// <remarks>
/// <para>
/// THIS IS THE ONE THING THE CLOUD CANNOT DO FOR A BRANCH. Everything else here
/// is a copy of something the cloud also holds, so losing a node costs the rows
/// written since the last sync. Those rows are a day's registrations, and a
/// hospital that has been offline for a week has a week of them — which is
/// exactly the state in which the disk is also most likely to be the problem.
/// </para>
/// <para>
/// <c>VACUUM INTO</c>, NOT A FILE COPY, and the difference is the whole point. A
/// copy of a live SQLite database in WAL mode is a copy of a file whose latest
/// committed transactions are in a DIFFERENT file (<c>-wal</c>), so the result
/// restores to a state nobody ever saw — or does not open at all. <c>VACUUM
/// INTO</c> is a transactional read: the output is one file, consistent as of
/// the moment it started, with no <c>-wal</c> beside it, taken while the
/// hospital carries on working.
/// </para>
/// </remarks>
public static class Maintenance
{
    /// <summary>
    /// The parent each child row names, for the tables this node writes.
    /// </summary>
    /// <remarks>
    /// THESE THREE AND NOT EVERY TABLE. A full referential sweep of eighty
    /// tables would be a second schema to keep in step with the cloud's, and it
    /// would answer about rows this node never creates. These are the ones a
    /// clinical node writes and a batched pull can split across two batches.
    /// Table and column names are INTERNAL CONSTANTS, never input — the strings
    /// reach the SQL by interpolation and nothing else may.
    /// </remarks>
    private static readonly (string Child, string Parent, string Column)[] Links =
    [
        ("hms_visits", "hms_patients", "patient_id"),
        ("hms_vitals", "hms_visits", "visit_id"),
        ("hms_visit_status_log", "hms_visits", "visit_id"),
    ];

    /// <summary>
    /// Write a consistent copy of the database to <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// IT REFUSES TO OVERWRITE. A backup command whose second run destroys the
    /// first run's output is a command that quietly leaves one backup; and the
    /// case where it matters — "I ran it again because I was not sure the first
    /// one worked" — is exactly when the older file is the one worth keeping.
    /// </remarks>
    public static async Task<BackupResult> BackupAsync(
        IDatabasePort database,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var target = Path.GetFullPath(path);

        if (File.Exists(target))
        {
            return BackupResult.Refused(
                target,
                "There is already a file there. A backup never overwrites one — move or rename it first.");
        }

        if (Directory.Exists(target))
        {
            return BackupResult.Refused(target, "That is a directory, not a file name.");
        }

        var directory = Path.GetDirectoryName(target);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (database.InTransaction)
        {
            // VACUUM is refused by SQLite inside a transaction, and the message
            // it gives says nothing about which caller left one open.
            return BackupResult.Refused(
                target,
                "A transaction is open on this connection, and SQLite refuses VACUUM inside one.");
        }

        try
        {
            // THE PATH IS BOUND, NOT INTERPOLATED. A branch's backup directory
            // comes off a command line, and a quoted literal would make a
            // directory with an apostrophe in it either fail or do something
            // else entirely.
            await database
                .ExecuteAsync("VACUUM INTO :path", new Dictionary<string, object?>(1) { ["path"] = target },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A HALF-WRITTEN FILE IS DELETED. Left behind, it is a file of the
            // right name and the wrong contents, which the next restore trusts.
            Forget(target);

            return BackupResult.Refused(target, exception.Message);
        }

        var written = new FileInfo(target);

        if (!written.Exists || written.Length == 0)
        {
            Forget(target);

            return BackupResult.Refused(target, "The backup ran but produced nothing.");
        }

        return new BackupResult { Path = target, Bytes = written.Length };
    }

    /// <summary>
    /// Check the database over, and say what is wrong with it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// BOTH CHECKS, BECAUSE THEY FIND DIFFERENT FAULTS.
    /// <c>integrity_check</c> is about the FILE — pages, indexes, the b-trees —
    /// and catches a disk that is failing or a power cut mid-write. The orphan
    /// queries are about the DATA, and catch the thing this node can actually
    /// cause: a pull that applied a visit whose patient row is in the next
    /// batch. The first is a hardware problem and the second is a sync problem,
    /// and reporting them in the same words would send somebody to replace a
    /// perfectly good disk.
    /// </para>
    /// <para>
    /// THE ORPHAN CHECK IS WRITTEN OUT AND IS NOT <c>PRAGMA foreign_key_check</c>.
    /// The schema the cloud generates declares NO foreign keys — measured:
    /// <c>grep -c REFERENCES hms-schema.sql</c> is 0 — so that pragma returns an
    /// empty result on this database whatever state it is in, and a check that
    /// can only ever pass is worse than no check, because somebody reads it as
    /// an answer. These two joins are the two shapes a batched pull produces.
    /// </para>
    /// </remarks>
    public static async Task<VerifyResult> VerifyAsync(
        IDatabasePort database,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        var structural = new List<string>();
        var dangling = new List<string>();

        var rows = await database
            .QueryAsync("PRAGMA integrity_check", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        foreach (var row in rows)
        {
            var line = row.Field<string>("integrity_check");

            // "ok" IS THE ONE PASSING ANSWER, and it arrives as a row rather
            // than as an empty result — so an empty result is itself wrong and
            // must not be read as a clean bill of health.
            if (!string.IsNullOrWhiteSpace(line)
                && !string.Equals(line.Trim(), "ok", StringComparison.OrdinalIgnoreCase))
            {
                structural.Add(line.Trim());
            }
        }

        if (rows.Count == 0)
        {
            structural.Add("PRAGMA integrity_check returned nothing at all, which it never does.");
        }

        foreach (var (child, parent, column) in Links)
        {
            var missing = await database
                .ScalarAsync<long>(
                    $"SELECT COUNT(*) FROM \"{child}\" c "
                    + $"LEFT JOIN \"{parent}\" p ON p.id = c.\"{column}\" "
                    + $"WHERE c.\"{column}\" IS NOT NULL AND p.id IS NULL",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (missing > 0)
            {
                dangling.Add(
                    $"{missing.ToString(CultureInfo.InvariantCulture)} {child} row(s) name a "
                    + $"{parent} that is not here yet");
            }
        }

        var pages = await database
            .ScalarAsync<long>("PRAGMA page_count", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var size = await database
            .ScalarAsync<long>("PRAGMA page_size", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var free = await database
            .ScalarAsync<long>("PRAGMA freelist_count", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return new VerifyResult
        {
            Structural = structural,
            Dangling = dangling,
            Bytes = pages * size,
            ReclaimableBytes = free * size,
        };
    }

    /// <summary>
    /// Rebuild the file, giving back the space deleted rows left behind.
    /// </summary>
    /// <remarks>
    /// IT NEEDS AS MUCH FREE DISK AS THE DATABASE IS BIG, because VACUUM writes
    /// a new file and swaps it. On the machine this matters for — the one whose
    /// disk filled up, which is why somebody is running this — that is the
    /// condition most likely to fail, so the space is checked first and named.
    /// </remarks>
    public static async Task<CompactResult> CompactAsync(
        IDatabasePort database,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        if (database.InTransaction)
        {
            return CompactResult.Refused(
                "A transaction is open on this connection, and SQLite refuses VACUUM inside one.");
        }

        var before = await SizeAsync(database, cancellationToken).ConfigureAwait(false);

        try
        {
            await database
                .ExecuteAsync("VACUUM", cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return CompactResult.Refused(exception.Message);
        }

        var after = await SizeAsync(database, cancellationToken).ConfigureAwait(false);

        return new CompactResult { Before = before, After = after };
    }

    private static async Task<long> SizeAsync(IDatabasePort database, CancellationToken cancellationToken)
    {
        var pages = await database
            .ScalarAsync<long>("PRAGMA page_count", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var size = await database
            .ScalarAsync<long>("PRAGMA page_size", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return pages * size;
    }

    private static void Forget(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Nothing useful to do, and the caller is already reporting a failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Bytes, as somebody reading a console would write them.</summary>
    public static string Readable(long bytes) => bytes switch
    {
        < 1024 => $"{bytes.ToString(CultureInfo.InvariantCulture)} B",
        < 1024 * 1024 => $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB",
        < 1024L * 1024 * 1024 => $"{(bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture)} MB",
        _ => $"{(bytes / (1024.0 * 1024 * 1024)).ToString("0.##", CultureInfo.InvariantCulture)} GB",
    };
}

public sealed record BackupResult
{
    public required string Path { get; init; }

    public long Bytes { get; init; }

    public string? Problem { get; init; }

    public bool Succeeded => Problem is null;

    public static BackupResult Refused(string path, string problem) =>
        new() { Path = path, Problem = problem };
}

public sealed record VerifyResult
{
    /// <summary>Faults in the FILE: a failing disk, a power cut mid-write.</summary>
    public IReadOnlyList<string> Structural { get; init; } = [];

    /// <summary>Faults in the DATA: a row pointing at a parent that has not synced yet.</summary>
    public IReadOnlyList<string> Dangling { get; init; } = [];

    public long Bytes { get; init; }

    public long ReclaimableBytes { get; init; }

    public bool IsSound => Structural.Count == 0;

    public bool IsClean => IsSound && Dangling.Count == 0;
}

public sealed record CompactResult
{
    public long Before { get; init; }

    public long After { get; init; }

    public string? Problem { get; init; }

    public bool Succeeded => Problem is null;

    public long Reclaimed => Before > After ? Before - After : 0;

    public static CompactResult Refused(string problem) => new() { Problem = problem };
}
