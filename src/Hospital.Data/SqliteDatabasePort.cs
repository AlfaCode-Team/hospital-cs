using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Ports;
using Microsoft.Data.Sqlite;

namespace Hospital.Data;

/// <summary>
/// <see cref="IDatabasePort"/> over a local SQLite file — the whole of a branch
/// node's storage.
/// </summary>
/// <remarks>
/// <para>
/// ONE CONNECTION, AND EVERY STATEMENT QUEUES BEHIND A GATE. This is the
/// decision in this file worth arguing about, so here is the argument.
/// </para>
/// <para>
/// A transaction lives on a connection. Share one connection between concurrent
/// requests without a gate and a statement from request B lands inside the
/// transaction request A opened — it commits with A, or rolls back with A, and
/// nothing in either request says so. Give every request its own connection
/// instead and that goes away, but SQLite then answers a second writer with
/// SQLITE_BUSY, which has to be retried at a layer that knows what the
/// transaction was trying to do. Neither of those is a trade a hospital's cash
/// drawer should depend on.
/// </para>
/// <para>
/// So: all access is serialised. While a transaction is open its owner holds the
/// gate, so nothing else can interleave; statements outside a transaction take
/// it one at a time. The cost is that concurrent requests queue, and the size of
/// that cost is what makes this the right answer here — a branch node serves one
/// building, and SQLite on a local disk commits in well under a millisecond. A
/// queue nobody can observe is a better outcome than a race nobody can see.
/// </para>
/// <para>
/// THE OWNER IS TRACKED IN AN <see cref="AsyncLocal{T}"/>, so the repository
/// calls made INSIDE a transaction pass straight through instead of deadlocking
/// against the gate their own caller is holding. That is the bug this mechanism
/// exists for: without it, the first query inside the first transaction waits
/// for ever on a semaphore it already owns.
/// </para>
/// <para>
/// AND THE WAY IT IS TRACKED IS TWO DELIBERATE ODDITIES, BOTH MEASURED. An
/// <c>AsyncLocal&lt;bool&gt;</c> written inside an <c>async</c> method is written
/// into THAT METHOD'S OWN copy of the execution context, and the copy is
/// discarded when the method returns — so the caller never sees it. Written that
/// way, every statement after the BEGIN still waited on the gate and the node
/// hung on its very first transaction, which is to say on provisioning its own
/// database. Hence:
/// </para>
/// <list type="bullet">
///   <item>
///     <description>
///       <see cref="BeginTransactionAsync"/> is NOT <c>async</c>. A plain method
///       body runs on the CALLER's execution context, so the assignment it makes
///       to the AsyncLocal is the caller's to see.
///     </description>
///   </item>
///   <item>
///     <description>
///       What is stored is a MUTABLE HOLDER, not a <c>bool</c>. Clearing the flag
///       at commit happens deep inside an async method, where an assignment to the
///       AsyncLocal itself would again go nowhere — but a field on an object the
///       caller is already holding a reference to is visible to everyone.
///     </description>
///   </item>
/// </list>
/// <para>
/// A flow that never began a transaction holds no holder, so it waits on the gate
/// — which is the correct answer: it must not interleave statements into somebody
/// else's open transaction.
/// </para>
/// <para>
/// WAL, AND A BUSY TIMEOUT ANYWAY. Write-ahead logging lets a reader — the
/// <c>sqlite3</c> CLI, a backup script, a second process — read while this one
/// writes. The busy timeout covers exactly that case: another PROCESS holding
/// the write lock, which the gate in here knows nothing about.
/// </para>
/// </remarks>
public sealed class SqliteDatabasePort : IDatabasePort, IAsyncDisposable, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Set on the flow that holds the gate for an open transaction.</summary>
    private static readonly AsyncLocal<GateHolder?> Holder = new();

    private SqliteTransaction? _transaction;
    private GateHolder? _owner;
    private bool _disposed;

    /// <summary>
    /// "This flow holds the gate", as a reference rather than a value.
    /// </summary>
    /// <remarks>
    /// See the class note. A value could only ever be set downward; a reference
    /// can be mutated by anyone who has it, which is what lets the commit —
    /// several async frames below the flow that began the transaction — release
    /// the claim.
    /// </remarks>
    private sealed class GateHolder
    {
        public bool Held;
    }

    public SqliteDatabasePort(string path, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,

            // Private, because the gate above is the only concurrency control
            // this type claims. "Shared" would add a second, different one.
            Cache = SqliteCacheMode.Private,

            // The timeout is for ANOTHER PROCESS holding the write lock. Within
            // this process the gate has already made the question moot.
            DefaultTimeout = 15,
        };

        _connection = new SqliteConnection(builder.ToString());

        try
        {
            _connection.Open();

            if (!readOnly)
            {
                // PRAGMAs, in the order they matter:
                //   journal_mode=WAL   a reader never blocks the writer
                //   synchronous=NORMAL fsync at checkpoints, not every commit.
                //                      With WAL this is durable across a process
                //                      crash and loses only the last commits to
                //                      a power cut — the trade every embedded
                //                      store makes, and stated here so it is a
                //                      decision rather than a default.
                //   foreign_keys=ON    the schema declares none (the PHP side
                //                      has none by design, so sync can apply a
                //                      batch in any order) but a future one
                //                      should be enforced rather than ignored.
                //   busy_timeout       belt and braces with DefaultTimeout.
                Pragma("journal_mode=WAL");
                Pragma("synchronous=NORMAL");
                Pragma("foreign_keys=ON");
                Pragma("busy_timeout=15000");
            }
        }
        catch (SqliteException e)
        {
            _connection.Dispose();

            throw Translate(e, "open the local database", path);
        }
    }

    public DatabaseDriver Driver => DatabaseDriver.Sqlite;

    /// <summary>
    /// Is a transaction open on this connection?
    /// </summary>
    /// <remarks>
    /// This is the CONNECTION's answer, not the calling flow's. Because the gate
    /// gives the transaction's owner exclusive use of the connection for its
    /// whole duration, the two can only differ for a flow that is waiting on the
    /// gate — and such a flow has no statement in flight to be confused by it.
    /// </remarks>
    public bool InTransaction => _transaction is not null;

    /// <summary>The file this port is open on, for a status screen to report.</summary>
    public string DataSource => _connection.DataSource;

    public async Task<IReadOnlyList<IDataRow>> QueryAsync(
        string sql,
        IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        return await WithGate(async () =>
        {
            await using var command = Command(sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            var rows = new List<IDataRow>();

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(Materialise(reader));
            }

            return (IReadOnlyList<IDataRow>)rows;
        }, "run a query", sql, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IDataRow?> QueryOneAsync(
        string sql,
        IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        return await WithGate(async () =>
        {
            await using var command = Command(sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? Materialise(reader)
                : null;
        }, "read one row", sql, cancellationToken).ConfigureAwait(false);
    }

    public async Task<T?> ScalarAsync<T>(
        string sql,
        IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        return await WithGate(async () =>
        {
            await using var command = Command(sql, parameters);
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            if (value is null || value is DBNull)
            {
                return default;
            }

            if (value is T direct)
            {
                return direct;
            }

            var underlying = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

            return (T?)Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
        }, "read a scalar", sql, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ExecuteAsync(
        string sql,
        IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        return await WithGate(async () =>
        {
            await using var command = Command(sql, parameters);

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, "run a statement", sql, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Portable insert-or-update, compiled to SQLite's <c>ON CONFLICT</c>.
    /// </summary>
    /// <remarks>
    /// AN EMPTY <paramref name="updateColumns"/> MEANS "INSERT IF ABSENT", and it
    /// compiles to <c>DO NOTHING</c> rather than to an update of no columns —
    /// which SQLite rejects as a syntax error. The distinction is in the port's
    /// contract and it is the one a caller is most likely to reach for, so it is
    /// tested rather than assumed.
    /// </remarks>
    public Task<int> UpsertAsync(
        string table,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyList<string> conflictColumns,
        IReadOnlyList<string>? updateColumns = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(conflictColumns);

        if (values.Count == 0)
        {
            throw new RepositoryException("An upsert needs at least one column.", layer: "repository.sqlite");
        }

        if (conflictColumns.Count == 0)
        {
            throw new RepositoryException(
                "An upsert needs the columns that identify an existing row.",
                layer: "repository.sqlite");
        }

        var columns = new List<string>(values.Keys);

        var assigned = updateColumns ?? columns.FindAll(c => !Contains(conflictColumns, c));

        var sql = new StringBuilder()
            .Append("INSERT INTO ").Append(Quote(table)).Append(" (")
            .AppendJoin(", ", Quoted(columns)).Append(") VALUES (")
            .AppendJoin(", ", Prefixed(columns)).Append(") ON CONFLICT (")
            .AppendJoin(", ", Quoted(conflictColumns)).Append(") DO ");

        if (assigned.Count == 0)
        {
            sql.Append("NOTHING");
        }
        else
        {
            sql.Append("UPDATE SET ");

            for (var i = 0; i < assigned.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                sql.Append(Quote(assigned[i])).Append(" = excluded.").Append(Quote(assigned[i]));
            }
        }

        return ExecuteAsync(sql.ToString(), values, cancellationToken);
    }

    public Task<string> LastInsertIdAsync(string? sequence = null, CancellationToken cancellationToken = default) =>
        ScalarAsync<long>("SELECT last_insert_rowid()", null, cancellationToken)
            .ContinueWith(
                t => t.Result.ToString(CultureInfo.InvariantCulture),
                cancellationToken,
                TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

    /// <summary>
    /// Open a transaction, and hold the gate until it ends.
    /// </summary>
    /// <remarks>
    /// Prefer the kernel's <c>TransactionManager</c>, which counts nesting. This
    /// is the primitive it drives, and calling it twice without an intervening
    /// commit is an error here rather than a silent second transaction — SQLite
    /// has no nested transactions, so the second BEGIN would either fail or
    /// quietly join the first.
    /// </remarks>
    public Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (_transaction is not null)
        {
            throw new RepositoryException(
                "A transaction is already open on this connection.",
                layer: "repository.sqlite");
        }

        // DELIBERATELY NOT `async`, AND THIS LINE IS WHY. See the class note: a
        // plain method body runs on the caller's execution context, so the caller
        // — and everything it awaits afterwards — sees this holder. An `async`
        // method would write it into a copy nobody else ever reads, and every
        // statement inside the transaction would then wait on a gate this flow
        // already owns.
        var holder = new GateHolder();
        Holder.Value = holder;

        return BeginCoreAsync(holder, cancellationToken);
    }

    private async Task BeginCoreAsync(GateHolder holder, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            _transaction = (SqliteTransaction)await _connection
                .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                .ConfigureAwait(false);

            // Only now: if BEGIN threw, the gate must be released by the catch
            // below and this flow must not be left claiming to hold it.
            holder.Held = true;
            _owner = holder;
        }
        catch (SqliteException e)
        {
            _gate.Release();

            throw Translate(e, "open a transaction", "BEGIN");
        }
        catch
        {
            _gate.Release();

            throw;
        }
    }

    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        EndTransaction(commit: true, cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken = default) =>
        EndTransaction(commit: false, cancellationToken);

    private async Task EndTransaction(bool commit, CancellationToken cancellationToken)
    {
        var transaction = _transaction;

        if (transaction is null)
        {
            // Rolling back when nothing is open is how a catch block behaves
            // after a failure BEFORE the begin. It is not an error.
            if (commit)
            {
                throw new RepositoryException(
                    "There is no open transaction to commit.",
                    layer: "repository.sqlite");
            }

            return;
        }

        try
        {
            if (commit)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SqliteException e)
        {
            throw Translate(e, commit ? "commit" : "roll back", commit ? "COMMIT" : "ROLLBACK");
        }
        finally
        {
            // THE GATE IS RELEASED EVEN IF THE COMMIT FAILED. A failed commit
            // still ends the transaction, and leaving the gate held would stop
            // the whole node rather than this one operation.
            await transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;

            // THROUGH THE FIELD, NOT THE AsyncLocal. This runs inside an async
            // method, so assigning the AsyncLocal here would be invisible to the
            // flow that began the transaction and its claim would outlive the
            // transaction — after which it would run every later statement
            // without the gate.
            if (_owner is not null)
            {
                _owner.Held = false;
                _owner = null;
            }

            _gate.Release();
        }
    }

    /// <summary>Run <paramref name="work"/> with the connection to itself.</summary>
    private async Task<T> WithGate<T>(
        Func<Task<T>> work,
        string what,
        string sql,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        // Already inside our own transaction: the gate is ours, so taking it
        // again would deadlock on the first statement of every transaction.
        var owned = Holder.Value is { Held: true };

        if (!owned)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (SqliteException e)
        {
            throw Translate(e, what, sql);
        }
        finally
        {
            if (!owned)
            {
                _gate.Release();
            }
        }
    }

    private SqliteCommand Command(string sql, IReadOnlyDictionary<string, object?>? parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;

        if (parameters is null)
        {
            return command;
        }

        foreach (var (key, value) in parameters)
        {
            // The repositories are written in the PHP project's `:name` style and
            // the kernel's samples use bare names. Both are accepted, and the
            // prefix is normalised here rather than in forty call sites.
            var name = key.Length > 0 && (key[0] == ':' || key[0] == '@' || key[0] == '$')
                ? key
                : ":" + key;

            command.Parameters.AddWithValue(name, Normalise(value));
        }

        return command;
    }

    /// <summary>
    /// A CLR value as something SQLite stores.
    /// </summary>
    /// <remarks>
    /// THE BOOL CASE IS NOT COSMETIC. `is_voided` is INTEGER in this schema, and
    /// Microsoft.Data.Sqlite binds a CLR bool as 0/1 — but a value that arrived
    /// from the cloud as JSON `true` and is bound back unchanged would be stored
    /// by some drivers as the TEXT "True", which `WHERE is_voided = 0` then
    /// silently fails to match. Everything is pinned to a storage class here.
    /// Timestamps are TEXT throughout, in the same 'yyyy-MM-dd HH:mm:ss' the PHP
    /// side writes, so the string comparison SYNC-7 does on `updated_at` orders
    /// correctly.
    /// </remarks>
    private static object Normalise(object? value) => value switch
    {
        null => DBNull.Value,
        bool flag => flag ? 1L : 0L,
        DateTime at => at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset at => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly on => on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Enum choice => Convert.ToInt64(choice, CultureInfo.InvariantCulture),
        decimal money => money.ToString(CultureInfo.InvariantCulture),
        _ => value,
    };

    private static SqliteDataRow Materialise(SqliteDataReader reader)
    {
        var values = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < reader.FieldCount; i++)
        {
            values[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        return new SqliteDataRow(values);
    }

    private void Pragma(string pragma)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA " + pragma + ";";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// A driver exception as a <see cref="RepositoryException"/>.
    /// </summary>
    /// <remarks>
    /// NOTHING FROM Microsoft.Data.Sqlite LEAVES THIS FILE. The port's own
    /// contract requires it, and the reason is that a SqliteException's message
    /// names the table and the constraint — which on this node would be rendered
    /// into an HTTP response read by whoever is standing at the till. The detail
    /// goes in the context, where a log keeps it and
    /// <c>RepositoryException.PublicMessage</c> does not repeat it.
    /// </remarks>
    /// <summary>
    /// A vendor failure as a <see cref="RepositoryException"/>.
    /// </summary>
    /// <remarks>
    /// THE VENDOR'S OWN SENTENCE IS IN THE MESSAGE, not only in the inner
    /// exception. "Failed to run a query." identifies nothing: an operator
    /// reading it in a log learns that a query failed, which they knew. SQLite's
    /// text names the table, the column or the constraint — the whole content of
    /// the report. The bound VALUES are not included and must not be: they are
    /// patient data, and this string goes to a log file.
    /// </remarks>
    private static RepositoryException Translate(SqliteException e, string what, string statement) =>
        new(
            $"Failed to {what}: {e.Message}",
            layer: "repository.sqlite",
            context: new Dictionary<string, object?>(3)
            {
                ["sqliteErrorCode"] = e.SqliteErrorCode,
                ["sqliteExtendedErrorCode"] = e.SqliteExtendedErrorCode,
                ["statement"] = statement,
            },
            innerException: e);

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> Quoted(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            yield return Quote(name);
        }
    }

    private static IEnumerable<string> Prefixed(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            yield return ":" + name;
        }
    }

    /// <summary>
    /// An identifier, quoted.
    /// </summary>
    /// <remarks>
    /// An identifier cannot be a bound parameter, so a table or column name
    /// reaching SQL is the one place injection is possible. Callers are expected
    /// to pass literals or names checked against a fixed list
    /// (<c>SyncCatalogue.AssertSynced</c> is the one that matters) — and a
    /// doubled quote here means even a name that slipped through cannot break
    /// out of the identifier.
    /// </remarks>
    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_transaction is not null)
        {
            // An open transaction at shutdown is abandoned work. Rolling it back
            // is the only honest end: committing it would persist half an
            // operation nobody completed.
            try
            {
                await _transaction.RollbackAsync().ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                // Already gone. Nothing to recover and nowhere to report it.
            }

            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }

        await _connection.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
