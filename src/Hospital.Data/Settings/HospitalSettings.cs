using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Settings;

/// <summary>
/// The hospital's own settings, as this node last received them.
/// </summary>
/// <remarks>
/// <para>
/// READ FROM <c>hms_settings</c>, WHICH ARRIVES DOWN THE SYNC. These are the
/// owner's decisions — what the hospital is called, what a receipt says at the
/// bottom — and they are made once, in the cloud, for every branch. The node
/// does not edit them; it reads whatever the last pull brought and prints it.
/// </para>
/// <para>
/// THIS NODE HAD NO READER FOR THE TABLE AT ALL until printing needed one. The
/// rows were arriving and being stored and nothing ever opened them, which was
/// invisible precisely because the only screens that existed did not need a
/// hospital's name. A receipt does: a receipt with no hospital on it is not a
/// receipt, it is a slip of paper with a number.
/// </para>
/// <para>
/// THREE LAYERS, NARROWEST FIRST, exactly as the cloud's
/// <c>HospitalSettings::load()</c> does it: this branch's own row, then the
/// hospital-wide row (<c>branch_id IS NULL</c>), then a built-in default. The
/// last layer is what makes a freshly provisioned node print something sensible
/// before anybody has opened the settings screen, which matters because the
/// first thing a new branch does is register a patient and print their card.
/// </para>
/// <para>
/// SNAPSHOTTED, NOT RE-READ PER CALL. A document reads six settings while
/// rendering; six round trips to SQLite for values that change monthly is waste,
/// and worse, a pull landing mid-render could give one document two different
/// hospital names. <see cref="SettingsRepository.LoadAsync"/> takes the snapshot
/// once per document.
/// </para>
/// </remarks>
public sealed class HospitalSettings
{
    public const string HospitalName = "hospital.name";

    public const string HospitalAddress = "hospital.address";

    public const string HospitalPhone = "hospital.phone";

    public const string HospitalLogo = "hospital.logo";

    public const string ReceiptFooter = "receipt.footer";

    /// <summary>
    /// How much of a bill must be paid before the work is released, per cent.
    /// </summary>
    /// <remarks>
    /// The cloud's <c>billing.deposit_release_percent</c>. Spelled here rather
    /// than inlined at its one reader so that a screen and a future write agree
    /// about which row they are reading.
    /// </remarks>
    public const string DepositReleasePercentKey = "billing.deposit_release_percent";

    private readonly IReadOnlyDictionary<string, string?> _values;

    public HospitalSettings(IReadOnlyDictionary<string, string?> values) => _values = values;

    /// <summary>What a node with no settings at all would print.</summary>
    public static HospitalSettings Empty { get; } =
        new(new Dictionary<string, string?>(0, StringComparer.Ordinal));

    /// <summary>
    /// The hospital's name, as printed at the top of everything.
    /// </summary>
    /// <remarks>
    /// THE FALLBACK IS A SENTENCE AND NOT A BLANK. An empty heading on a
    /// patient's card looks like a rendering fault and gets reported as one; a
    /// card that says "Hospital name not set" is self-diagnosing, and whoever
    /// picks it up knows exactly which screen fixes it.
    /// </remarks>
    public string Name => Text(HospitalName, "Hospital name not set");

    public string Address => Text(HospitalAddress, "");

    public string Phone => Text(HospitalPhone, "");

    public string Logo => Text(HospitalLogo, "");

    public string Footer => Text(ReceiptFooter, "Thank you. Get well soon.");

    /// <summary>A setting as text.</summary>
    public string Text(string key, string fallback = "")
    {
        if (!_values.TryGetValue(key, out var value) || value is null)
        {
            return fallback;
        }

        var trimmed = value.Trim();

        // AN EMPTY STORED VALUE FALLS BACK, which is the opposite of how the
        // kernel treats configuration and right for this table. A setting row
        // cleared by an administrator means "I have nothing to say here", not
        // "print a blank line where the hospital's address goes".
        return trimmed.Length == 0 ? fallback : trimmed;
    }

    /// <summary>A setting as a flag. Accepts <c>1/true/yes/on</c>.</summary>
    public bool Flag(string key, bool fallback = false)
    {
        var value = Text(key, "").ToLowerInvariant();

        return value switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => fallback,
        };
    }

    /// <summary>A setting as a whole number.</summary>
    public int Number(string key, int fallback = 0) =>
        int.TryParse(Text(key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    /// <summary>
    /// How much of a bill has to be paid before the laboratory, the pharmacy or
    /// the ward may hand the work over.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 100 IS THE DEFAULT AND IS EXACTLY THE OLD RULE. At 100 the deposit IS the
    /// total, so it can only be met when the balance is zero — which is what
    /// every hospital was running before the setting existed. A branch that
    /// never receives the row therefore behaves as it always did, and that is
    /// the only safe default for a number that decides whether a patient is
    /// treated.
    /// </para>
    /// <para>
    /// 0 IS A REAL POLICY AND NOT AN UNSET VALUE: a hospital that treats first
    /// and bills afterwards sets 0 and everything releases. Said explicitly
    /// because a guard "rejecting" 0 would silently turn that policy into 100 —
    /// the cloud's <c>ReleaseGate</c> makes the same point in both directions.
    /// </para>
    /// <para>
    /// CLAMPED HERE AS WELL AS IN THE QUERY. A settings box can be typed into,
    /// and a stored 250 should read back as "the whole bill" rather than as a
    /// demand for two and a half times it. An unreadable value falls back to 100
    /// through <see cref="Number"/>, which is the cautious direction: a blank
    /// row must not read as "release everything".
    /// </para>
    /// </remarks>
    public int DepositReleasePercent =>
        Math.Max(0, Math.Min(100, Number(DepositReleasePercentKey, 100)));

    /// <summary>Everything, for a settings screen.</summary>
    public IReadOnlyDictionary<string, string?> All => _values;
}

/// <summary>Reading <c>hms_settings</c> for this branch.</summary>
public sealed class SettingsRepository
{
    private readonly IDatabasePort _db;

    public SettingsRepository(IDatabasePort db) => _db = db;

    /// <summary>
    /// Take a snapshot of the settings in force on this branch.
    /// </summary>
    /// <remarks>
    /// ONE QUERY FOR BOTH LAYERS, ordered so the branch's own row is read LAST
    /// and therefore wins. Two queries would be clearer to read and would have a
    /// race between them; this way the narrowing is a property of the ORDER BY
    /// and cannot be got wrong by a caller.
    /// </remarks>
    public async Task<HospitalSettings> LoadAsync(
        string? branchId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            """
            SELECT setting_key, setting_value, branch_id
              FROM hms_settings
             WHERE is_voided = 0
               AND (branch_id IS NULL OR branch_id = :branch)
             ORDER BY CASE WHEN branch_id IS NULL THEN 0 ELSE 1 END, updated_at
            """,
            new Dictionary<string, object?>(1) { ["branch"] = branchId },
            cancellationToken).ConfigureAwait(false);

        var values = new Dictionary<string, string?>(rows.Count, StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var key = row.Field<string>("setting_key");

            if (!string.IsNullOrWhiteSpace(key))
            {
                values[key] = row.Field<string>("setting_value");
            }
        }

        return new HospitalSettings(values);
    }
}
