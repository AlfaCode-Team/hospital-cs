using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// Opens a branch node's local database and brings it up to the schema this
/// build expects.
/// </summary>
/// <remarks>
/// <para>
/// THE SCHEMA IS THE CLOUD'S SCHEMA, VERBATIM. <c>Schema/hms-schema.sql</c> was
/// lifted out of a provisioned PHP tenant database rather than written again
/// here, and that is the single decision this whole project rests on: because a
/// local row has exactly the columns the cloud's row has, synchronisation is a
/// whole-row upsert with no mapping layer, no field translation and nothing to
/// keep in step as the schema grows. A hand-written C# schema would have been a
/// second source of truth, and the first column that drifted would have been
/// found by a nurse rather than by a test.
/// </para>
/// <para>
/// APPLYING IT IS IDEMPOTENT — every statement is <c>CREATE TABLE IF NOT
/// EXISTS</c>-equivalent by being run only when the table is absent. A node
/// that starts for the hundredth time does no work here.
/// </para>
/// <para>
/// WHAT THIS DELIBERATELY DOES NOT DO IS MIGRATE. There is no version table and
/// no down path. A branch node's database is a REPLICA whose authority is the
/// cloud: the recovery for a schema that has moved on is to take the new build,
/// which creates what is missing, and let sync refill it. Inventing a migration
/// engine here would be inventing a second one — LetMigrate already owns that
/// job on the PHP side, and two engines disagreeing about one schema is worse
/// than one engine and a documented rebuild.
/// </para>
/// </remarks>
public static class LocalStore
{
    /// <summary>
    /// The embedded schema files, applied in this order.
    /// </summary>
    /// <remarks>
    /// TWO FILES, AND THE SPLIT IS LOAD-BEARING. <c>hms-schema.sql</c> is the
    /// cloud's schema verbatim and is regenerated from a provisioned tenant
    /// database; <c>node-local.sql</c> holds the handful of tables that belong to
    /// this computer and must never be sent anywhere. Keeping them in one file
    /// would mean the next regeneration silently deleted the local ones, and the
    /// node would start, provision, and lose its record of refused rows.
    /// </remarks>
    private static readonly string[] SchemaResources = ["hms-schema.sql", "node-local.sql"];

    /// <summary>
    /// Where a node keeps its data when nothing says otherwise.
    /// </summary>
    /// <remarks>
    /// Under the per-user data directory, never beside the executable: on
    /// Windows that is <c>Program Files</c>, which a standard user — and a
    /// service running as <c>NETWORK SERVICE</c> — cannot write.
    /// </remarks>
    public static string DefaultPath(string branchCode)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrEmpty(root))
        {
            root = Path.GetTempPath();
        }

        var slug = Slug(branchCode);

        return Path.Combine(root, "hkm-hospital", "data", slug + ".sqlite");
    }

    /// <summary>
    /// Open the database at <paramref name="path"/>, creating and populating it
    /// if it is not there yet.
    /// </summary>
    /// <returns>
    /// The port, and whether this call created the schema — which a host reports,
    /// because "a brand new empty database" and "the database with your
    /// hospital in it" look identical on a console and are very different things
    /// to have opened.
    /// </returns>
    public static async Task<(SqliteDatabasePort Database, bool Created)> OpenAsync(
        string path,
        ILoggerPort? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var existed = File.Exists(path);
        var database = new SqliteDatabasePort(path);

        try
        {
            var created = await EnsureSchemaAsync(database, logger, cancellationToken).ConfigureAwait(false);

            logger?.Log(
                LogLevel.Notice,
                existed ? "hospital.store_opened" : "hospital.store_created",
                new Dictionary<string, object?>(3)
                {
                    ["path"] = path,
                    ["statementsApplied"] = created,
                    ["existedBefore"] = existed,
                });

            return (database, created > 0);
        }
        catch
        {
            await database.DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    /// Create whatever the embedded schema declares and this database lacks.
    /// </summary>
    /// <returns>How many statements were run.</returns>
    /// <remarks>
    /// STATEMENT BY STATEMENT, NOT AS ONE SCRIPT, and inside one transaction.
    /// One script would be shorter, but a failure half way through would leave a
    /// partly-created database that the next start treats as complete — the
    /// missing table is then discovered by whichever screen needs it. A
    /// transaction makes the outcome all or nothing, which is what "the node
    /// provisions itself" has to mean to be trustworthy.
    /// </remarks>
    public static async Task<int> EnsureSchemaAsync(
        IDatabasePort database,
        ILoggerPort? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        var statements = SchemaStatements();
        var present = await ExistingObjectsAsync(database, cancellationToken).ConfigureAwait(false);

        var pending = new List<string>();

        foreach (var (name, sql) in statements)
        {
            if (!present.Contains(name))
            {
                pending.Add(sql);
            }
        }

        if (pending.Count == 0)
        {
            return 0;
        }

        await database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            foreach (var sql in pending)
            {
                await database.ExecuteAsync(sql, null, cancellationToken).ConfigureAwait(false);
            }

            await database.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await database.RollbackAsync(cancellationToken).ConfigureAwait(false);

            throw;
        }

        logger?.Log(
            LogLevel.Notice,
            "hospital.schema_applied",
            new Dictionary<string, object?>(1) { ["statements"] = pending.Count });

        return pending.Count;
    }

    /// <summary>Every table and index already in the database.</summary>
    private static async Task<HashSet<string>> ExistingObjectsAsync(
        IDatabasePort database,
        CancellationToken cancellationToken)
    {
        var rows = await database
            .QueryAsync(
                "SELECT name FROM sqlite_master WHERE type IN ('table', 'index') AND name IS NOT NULL",
                null,
                cancellationToken)
            .ConfigureAwait(false);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var name = row.Field<string>("name");

            if (!string.IsNullOrEmpty(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// The embedded schema, split into (object name, statement) pairs.
    /// </summary>
    /// <remarks>
    /// The splitter is deliberately simple — the file is machine-generated by
    /// <c>sqlite3 .schema</c>, so every statement ends with a semicolon at the
    /// end of a line and none of them contains one inside a string literal.
    /// A general SQL splitter would be more code with more to go wrong on input
    /// that is not general.
    /// </remarks>
    public static IReadOnlyList<(string Name, string Sql)> SchemaStatements()
    {
        var text = ReadSchema();
        var statements = new List<(string, string)>();
        var current = new System.Text.StringBuilder();

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');

            // Comments and blanks between statements, not inside one.
            if (current.Length == 0 && (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal)))
            {
                continue;
            }

            current.Append(trimmed).Append('\n');

            if (!trimmed.TrimEnd().EndsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            var sql = current.ToString().Trim();
            current.Clear();

            var name = ObjectName(sql);

            if (name is not null)
            {
                statements.Add((name, sql));
            }
        }

        if (statements.Count == 0)
        {
            throw new RepositoryException(
                "The embedded hospital schema is empty.",
                layer: "repository.sqlite");
        }

        return statements;
    }

    /// <summary>The table or index a CREATE statement declares.</summary>
    private static string? ObjectName(string sql)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            sql,
            """^CREATE\s+(?:UNIQUE\s+)?(?:TABLE|INDEX)\s+(?:IF\s+NOT\s+EXISTS\s+)?"?(?<name>[A-Za-z_0-9]+)"?""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(1));

        return match.Success ? match.Groups["name"].Value : null;
    }

    private static string ReadSchema()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var text = new System.Text.StringBuilder();

        foreach (var resource in SchemaResources)
        {
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new RepositoryException(
                    $"The hospital schema resource \"{resource}\" is not embedded in this build.",
                    layer: "repository.sqlite");

            using var reader = new StreamReader(stream);

            // A newline between them: the splitter works line by line, and a file
            // that does not end in one would join its last statement to the next
            // file's first.
            text.Append(reader.ReadToEnd()).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A branch code as a filename component.</summary>
    public static string Slug(string value)
    {
        var slug = new System.Text.StringBuilder(value.Length);

        foreach (var character in value.Trim().ToLowerInvariant())
        {
            slug.Append(char.IsLetterOrDigit(character) ? character : '-');
        }

        var result = slug.ToString().Trim('-');

        return result.Length == 0 ? "branch" : result;
    }

    /// <summary>
    /// The timestamp format every table in this schema stores.
    /// </summary>
    /// <remarks>
    /// ONE FORMAT, IN UTC, BECAUSE SYNC-7 COMPARES THESE AS STRINGS. The cloud
    /// settles a shared-data collision with <c>incoming &lt;= local</c> on
    /// <c>updated_at</c> — a string comparison — so a node writing a different
    /// format, or a local time, does not merely look odd: it loses or wins
    /// collisions by accident. 'yyyy-MM-dd HH:mm:ss' sorts lexicographically in
    /// the same order it sorts chronologically, which is the property being
    /// relied on.
    /// </remarks>
    public static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Read a timestamp back out of a column, or null if it is not one.
    /// </summary>
    /// <remarks>
    /// EXACT, AND ASSUMED UTC. A general <c>DateTimeOffset.Parse</c> would accept
    /// what this schema never writes and — worse — would read a bare
    /// 'yyyy-MM-dd HH:mm:ss' as LOCAL time, so every duration computed from it
    /// would be out by the machine's offset. That is three hours in Kampala, on a
    /// number a nurse reads to decide who is seen next.
    ///
    /// NULL RATHER THAN A THROW on anything else: these strings come from a
    /// synchronised table, which means another branch's build wrote some of them.
    /// </remarks>
    public static DateTimeOffset? Parse(string? stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp))
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(
            stamp,
            "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// Whole minutes between a stored timestamp and <paramref name="now"/>, floored at zero.
    /// </summary>
    /// <remarks>
    /// FLOORED AT ZERO because a row written by a branch whose clock is ahead
    /// would otherwise report a negative wait, which renders as "waiting -4
    /// minutes" on a queue. The clock check at sign-in is what reports the cause;
    /// this just stops it reaching a screen as nonsense.
    /// </remarks>
    public static int MinutesSince(string? stamp, DateTimeOffset now)
    {
        var at = Parse(stamp);

        if (at is null)
        {
            return 0;
        }

        var minutes = (now - at.Value).TotalMinutes;

        return minutes <= 0 ? 0 : (int)Math.Floor(minutes);
    }
}
