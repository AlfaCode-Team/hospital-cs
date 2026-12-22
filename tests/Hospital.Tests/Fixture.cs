using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Data.Policy;

namespace Hospital.Tests;

/// <summary>
/// A real SQLite database, with the real schema, in a temporary directory.
/// </summary>
/// <remarks>
/// <para>
/// A REAL FILE, NOT <c>:memory:</c> AND NOT A FAKE. Every behaviour worth pinning
/// in this project is SQLite's or the schema's: <c>ON CONFLICT DO UPDATE</c>,
/// what <c>rev</c> ordering does across tables, whether a transaction actually
/// rolls back. A fake database would agree with whatever the test expected.
/// </para>
/// <para>
/// CLOSED BEFORE THE FILE IS REMOVED. WAL leaves <c>-wal</c> and <c>-shm</c>
/// beside the database and they are only folded in and deleted when the last
/// connection closes; unlinking first leaves both behind and, on Windows, fails
/// outright.
/// </para>
/// </remarks>
public sealed class Fixture : IAsyncDisposable
{
    private readonly string _directory;

    private Fixture(string directory, SqliteDatabasePort database, FrozenClock clock)
    {
        _directory = directory;
        Database = database;
        Clock = clock;
        BranchId = "11111111-1111-4111-8111-111111111111";
        Work = new UnitOfWork(database, clock, BranchId, deviceId: "test");
        Audit = new AuditTrail(database, Work);
        Permits = new Permits(new GrantStore(database, clock));
    }

    public SqliteDatabasePort Database { get; }

    public FrozenClock Clock { get; }

    public string BranchId { get; }

    /// <summary>
    /// The branch code that goes in every document number this fixture issues.
    /// </summary>
    /// <remarks>
    /// NOT BLANK AND NOT "LOCAL". NumberSequence refuses to issue a number
    /// without a branch code, by design (SRS 6.3), so a fixture without one
    /// would make every numbered write in the suite fail for a reason that has
    /// nothing to do with what is being tested.
    /// </remarks>
    public string BranchCode => "TS";

    public UnitOfWork Work { get; }

    /// <summary>
    /// The audit trail every service takes.
    /// </summary>
    /// <remarks>
    /// A REAL ONE, NOT A FAKE. It writes to the same database the test is
    /// already using, so a test can assert on <c>hms_audit_log</c> — which is
    /// the only way to catch the failure this type is designed around: a line
    /// written with <c>rev = 0</c>, which no amount of mocking would show.
    /// </remarks>
    public AuditTrail Audit { get; }

    /// <summary>
    /// The permit factory, reading the fixture's own <c>hms_access_grants</c>.
    /// </summary>
    /// <remarks>
    /// REAL, NOT A FAKE. The table is in the fixture's schema and is empty
    /// unless a test seeds it, so a test that is not about permissions pays one
    /// indexed read against an empty table — and a test that IS about them gets
    /// the production code path rather than a second implementation of it.
    /// </remarks>
    public Permits Permits { get; }

    /// <summary>
    /// The fixture's own temporary directory — deleted whole on dispose.
    /// </summary>
    /// <remarks>
    /// NOT NAMED "Directory". A property of that name shadows
    /// <see cref="System.IO.Directory"/> inside this class, so every
    /// <c>Directory.CreateDirectory</c> in the file stops compiling.
    /// </remarks>
    public string Folder => _directory;

    public static async Task<Fixture> CreateAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hospital-cs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var (database, _) = await LocalStore
            .OpenAsync(Path.Combine(directory, "node.sqlite"))
            .ConfigureAwait(false);

        var clock = new FrozenClock(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var fixture = new Fixture(directory, database, clock);

        await fixture.Work.EnsureStateRowAsync().ConfigureAwait(false);

        return fixture;
    }

    /// <summary>Insert a row directly, at a chosen revision. The arranging half of a test.</summary>
    public Task SeedAsync(string table, string id, long rev, string updatedAt, params (string Column, object? Value)[] extra)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["branch_id"] = BranchId,
            ["rev"] = rev,
            ["device_id"] = "test",
            ["is_voided"] = 0,
            ["created_at"] = updatedAt,
            ["updated_at"] = updatedAt,
        };

        foreach (var (column, value) in extra)
        {
            values[column] = value;
        }

        return Database.UpsertAsync(table, values, ["id"]);
    }

    public async Task<long> RevOfAsync(string table, string id) =>
        await Database.ScalarAsync<long>(
            $"SELECT rev FROM {table} WHERE id = :id",
            new Dictionary<string, object?> { ["id"] = id }).ConfigureAwait(false);

    public async Task<string?> ValueOfAsync(string table, string id, string column) =>
        await Database.ScalarAsync<string>(
            $"SELECT {column} FROM {table} WHERE id = :id",
            new Dictionary<string, object?> { ["id"] = id }).ConfigureAwait(false);

    public async Task<int> CountAsync(string table) =>
        await Database.ScalarAsync<int>($"SELECT COUNT(*) FROM {table}").ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        await Database.DisposeAsync().ConfigureAwait(false);

        // A disposed connection goes back to Microsoft.Data.Sqlite's pool, still
        // holding the file open — and Windows will not delete an open file. So
        // every fixture's folder was left behind, ~2.5 MB a test, until the
        // runs had filled the disk. Empty the pool first.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a suite over.
        }
    }
}
