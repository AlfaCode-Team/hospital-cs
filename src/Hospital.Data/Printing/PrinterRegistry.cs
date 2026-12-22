using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Printing;

/// <summary>
/// The printers this node knows about — <c>node_printers</c>.
/// </summary>
/// <remarks>
/// <para>
/// CODE ASKS FOR A ROLE, NEVER A PRINTER. <see cref="ForRoleAsync"/> is the
/// method the rest of the system uses: "give me the receipt printer". Replacing
/// a broken thermal printer, moving it from USB to the network, or putting the
/// records office's A4 laser on a different address are then all one row in this
/// table and no code change anywhere.
/// </para>
/// <para>
/// NO WRITE STAMP, because nothing synchronises this table — see
/// <see cref="NodeState"/> for the same reasoning. A revision and a branch here
/// would be decoration, and worse, they would make the table look like
/// something that belongs in <c>SyncCatalogue</c>.
/// </para>
/// </remarks>
public sealed class PrinterRegistry
{
    private const string Columns =
        "id, name, role, transport, address, paper, model, is_default, is_enabled, cut_paper, "
        + "open_drawer, last_ok_at, last_error, last_error_at";

    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public PrinterRegistry(IDatabasePort db, IClockPort clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>Every printer, the defaults of each role first.</summary>
    public async Task<IReadOnlyList<PrinterTarget>> AllAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            "SELECT " + Columns + " FROM node_printers ORDER BY role, is_default DESC, name",
            null,
            cancellationToken).ConfigureAwait(false);

        var printers = new List<PrinterTarget>(rows.Count);

        foreach (var row in rows)
        {
            printers.Add(Read(row));
        }

        return printers;
    }

    public async Task<PrinterTarget?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT " + Columns + " FROM node_printers WHERE id = :id",
            new Dictionary<string, object?>(1) { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Read(row);
    }

    /// <summary>
    /// The printer to use for a role.
    /// </summary>
    /// <remarks>
    /// THE DEFAULT FIRST, THEN ANY ENABLED ONE. Falling back matters more than
    /// it looks: a branch whose default receipt printer is unplugged and which
    /// has a second one on the next desk should print there rather than stop
    /// taking payments. Only disabled printers are skipped, because disabled is
    /// an operator saying "not this one".
    /// </remarks>
    public async Task<PrinterTarget?> ForRoleAsync(
        string role,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT " + Columns + " FROM node_printers "
            + "WHERE role = :role AND is_enabled = 1 ORDER BY is_default DESC, name LIMIT 1",
            new Dictionary<string, object?>(1) { ["role"] = role },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Read(row);
    }

    /// <summary>
    /// Add a printer or change one.
    /// </summary>
    /// <remarks>
    /// MAKING ONE THE DEFAULT UNSETS THE OTHERS OF ITS ROLE, in the same call.
    /// Two defaults for one role is not an error anybody would notice — the
    /// query simply returns whichever sorts first — so the invariant is kept
    /// here rather than trusted to a screen.
    /// </remarks>
    public async Task<PrinterTarget> SaveAsync(
        PrinterTarget printer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(printer);

        var now = LocalStore.Stamp(_clock.UtcNow);
        var id = string.IsNullOrWhiteSpace(printer.Id) ? UnitOfWork.NewId() : printer.Id;

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["name"] = printer.Name.Trim(),
            ["role"] = printer.Role,
            ["transport"] = printer.Transport,
            ["address"] = printer.Address.Trim(),
            ["paper"] = printer.Paper,
            ["model"] = printer.Model,
            ["is_default"] = printer.IsDefault ? 1 : 0,
            ["is_enabled"] = printer.IsEnabled ? 1 : 0,
            ["cut_paper"] = printer.CutPaper ? 1 : 0,
            ["open_drawer"] = printer.OpenDrawer ? 1 : 0,
            ["created_at"] = now,
            ["updated_at"] = now,
        };

        await _db.UpsertAsync(
            "node_printers",
            values,
            ["id"],

            // created_at IS NOT UPDATED. The same reasoning as WriteStamp's: an
            // edit that rewrote it would erase when this printer was first set
            // up, which is the one fact that dates a branch's installation.
            ["name", "role", "transport", "address", "paper", "model", "is_default", "is_enabled",
                "cut_paper", "open_drawer", "updated_at"],
            cancellationToken).ConfigureAwait(false);

        if (printer.IsDefault)
        {
            await _db.ExecuteAsync(
                "UPDATE node_printers SET is_default = 0, updated_at = :at "
                + "WHERE role = :role AND id <> :id AND is_default = 1",
                new Dictionary<string, object?>(3)
                {
                    ["at"] = now,
                    ["role"] = printer.Role,
                    ["id"] = id,
                },
                cancellationToken).ConfigureAwait(false);
        }

        return printer with { Id = id };
    }

    public async Task<bool> RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        var removed = await _db.ExecuteAsync(
            "DELETE FROM node_printers WHERE id = :id",
            new Dictionary<string, object?>(1) { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return removed > 0;
    }

    /// <summary>
    /// Record how a printer behaved.
    /// </summary>
    /// <remarks>
    /// BOTH OUTCOMES ARE KEPT, and the success does not clear the last failure.
    /// "It worked at 08:14 and failed at 08:19" is a paper jam; "it has never
    /// worked and failed at 08:19" is almost always a wrong address, and those
    /// want different people. Clearing the error on success would erase exactly
    /// the distinction.
    /// </remarks>
    public Task RecordAsync(
        string id,
        bool delivered,
        string? problem,
        CancellationToken cancellationToken = default)
    {
        var now = LocalStore.Stamp(_clock.UtcNow);

        return delivered
            ? _db.ExecuteAsync(
                "UPDATE node_printers SET last_ok_at = :at, updated_at = :at WHERE id = :id",
                new Dictionary<string, object?>(2) { ["at"] = now, ["id"] = id },
                cancellationToken)
            : _db.ExecuteAsync(
                "UPDATE node_printers SET last_error = :problem, last_error_at = :at, updated_at = :at "
                + "WHERE id = :id",
                new Dictionary<string, object?>(3)
                {
                    ["problem"] = problem,
                    ["at"] = now,
                    ["id"] = id,
                },
                cancellationToken);
    }

    private static PrinterTarget Read(IDataRow row) => new()
    {
        Id = row.Field<string>("id") ?? "",
        Name = row.Field<string>("name") ?? "",
        Role = row.Field<string>("role") ?? PrinterRole.Receipt,
        Transport = row.Field<string>("transport") ?? PrinterTransport.Folder,
        Address = row.Field<string>("address") ?? "",
        Paper = row.Field<string>("paper") ?? PaperKind.Roll80,
        Model = row.Field<string>("model") ?? PrinterModel.Fallback,
        IsDefault = row.Field<bool>("is_default"),
        IsEnabled = row.Field<bool>("is_enabled"),
        CutPaper = row.Field<bool>("cut_paper"),
        OpenDrawer = row.Field<bool>("open_drawer"),
        LastOkAt = row.Field<string>("last_ok_at"),
        LastError = row.Field<string>("last_error"),
        LastErrorAt = row.Field<string>("last_error_at"),
    };
}
