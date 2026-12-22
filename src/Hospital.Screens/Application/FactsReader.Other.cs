using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Hospital.Screens.Application;

/// <summary>The blood fridge and this branch's sync state.</summary>
public sealed partial class FactsReader
{
    // ── Fridge — the cloud's GET /blood/fridge ───────────────────────────

    private static readonly Dictionary<string, string> ComponentLabels = new(StringComparer.Ordinal)
    {
        ["whole_blood"] = "Whole blood",
        ["packed_cells"] = "Packed red cells",
        ["plasma"] = "Plasma",
        ["platelets"] = "Platelets",
        ["cryoprecipitate"] = "Cryoprecipitate",
    };

    /// <remarks>
    /// Units on the shelf by component and group, and how many of them expire
    /// within seven days — counted on the stored expiry DATE, which is a
    /// calendar day in the hospital's own time.
    /// </remarks>
    private async Task<Figures> FridgeAsync(CancellationToken cancellationToken)
    {
        var today = Today();

        var rows = await RowsAsync(
            "SELECT u.component, u.blood_group, u.rhesus, u.status, COUNT(*) AS units,"
            + " SUM(CASE WHEN u.expires_on <= :horizon AND u.expires_on >= :today THEN 1 ELSE 0 END) AS expiring"
            + " FROM hms_blood_units u WHERE u.is_voided = 0 AND u.branch_id = :branch"
            + " AND u.status IN ('quarantine', 'available', 'reserved')"
            + " GROUP BY u.component, u.blood_group, u.rhesus, u.status"
            + " ORDER BY u.component ASC, u.blood_group ASC, u.rhesus ASC",
            Bind(("today", Text(today)), ("horizon", Text(today.AddDays(7)))),
            cancellationToken).ConfigureAwait(false);

        var groups = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        var order = new List<string>();

        foreach (var row in rows)
        {
            var component = Convert.ToString(row["component"], CultureInfo.InvariantCulture) ?? "";
            var key = component + "|" + row["blood_group"] + "|" + row["rhesus"];

            if (!groups.TryGetValue(key, out var group))
            {
                group = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["component"] = ComponentLabels.GetValueOrDefault(component, component),
                    ["blood_group"] = row["blood_group"],
                    ["rhesus"] = row["rhesus"],
                    ["available"] = 0L,
                    ["reserved"] = 0L,
                    ["quarantine"] = 0L,
                    ["expiring_within_7_days"] = 0L,
                };
                groups[key] = group;
                order.Add(key);
            }

            var status = Convert.ToString(row["status"], CultureInfo.InvariantCulture) ?? "";

            if (group.ContainsKey(status))
            {
                group[status] = (long)group[status]! + Long(row["units"]);
            }

            group["expiring_within_7_days"] = (long)group["expiring_within_7_days"]! + Long(row["expiring"]);
        }

        long Sum(string field) => groups.Values.Sum(group => (long)group[field]!);

        return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["available"] = Sum("available"),
            ["reserved"] = Sum("reserved"),
            ["quarantine"] = Sum("quarantine"),
            ["expiringWithin7Days"] = Sum("expiring_within_7_days"),
            ["asOf"] = Text(today),
            ["groups"] = order.Select(key => (object?)groups[key]).ToList(),
        });
    }

    // ── Sync — the cloud's GET /sync/status, as this branch keeps it ─────

    /// <remarks>
    /// THIS BRANCH'S OWN BOOKKEEPING, from <c>hms_sync_state</c>. The "This
    /// node" tab carries the live view with the Sync now button; this screen
    /// is the same facts under the cloud's names, for a person who opened it
    /// from the menu.
    /// </remarks>
    private async Task<Figures> SyncAsync(CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT current_rev, pushed_through, pulled_through, last_success_at, last_push_at,"
            + " last_pull_at, last_error, last_error_at FROM hms_sync_state WHERE branch_id = :branch LIMIT 1",
            Bind(),
            cancellationToken).ConfigureAwait(false);

        var state = rows.Count > 0 ? rows[0] : new Dictionary<string, object?>();

        return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["currentRev"] = Long(state.GetValueOrDefault("current_rev")),
            ["pushedThrough"] = Long(state.GetValueOrDefault("pushed_through")),
            ["pulledThrough"] = Long(state.GetValueOrDefault("pulled_through")),
            ["lastSuccessAt"] = state.GetValueOrDefault("last_success_at"),
            ["lastPushAt"] = state.GetValueOrDefault("last_push_at"),
            ["lastPullAt"] = state.GetValueOrDefault("last_pull_at"),
            ["lastError"] = state.GetValueOrDefault("last_error"),
            ["lastErrorAt"] = state.GetValueOrDefault("last_error_at"),
        });
    }
}
