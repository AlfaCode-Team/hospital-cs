using System;
using System.Collections.Generic;

namespace Hospital.Clinical.Domain;

/// <summary>
/// The kinds of visit, SRS 4.3.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S THREE STRINGS, on a synced column. Source:
/// <c>hkm-plugin-hospital/Domain/ValueObjects/VisitType.php</c>. <c>hms_visits</c>
/// goes up to the cloud, where <c>VisitType::parse()</c> throws on anything else.
/// </para>
/// <para>
/// IT IS A SHORTER LIST THAN IT LOOKS. "Emergency" and "antenatal" are not visit
/// TYPES in this system — an emergency is a walk-in that skips triage, and
/// antenatal is a department a visit is seen by. Encoding them here would put
/// the same fact in two columns.
/// </para>
/// </remarks>
public static class VisitType
{
    public const string WalkIn = "walk_in";
    public const string Outpatient = "opd";
    public const string Inpatient = "ipd";

    public static IReadOnlyList<string> All => [WalkIn, Outpatient, Inpatient];

    public static bool Exists(string type) =>
        type is WalkIn or Outpatient or Inpatient;

    public static string Label(string type) =>
        type switch
        {
            WalkIn => "Walk-in",
            Outpatient => "Outpatient",
            Inpatient => "Inpatient",
            _ => type,
        };

    /// <summary>SRS 4.3: a walk-in may go straight to the doctor.</summary>
    public static bool MaySkipTriage(string type) =>
        string.Equals(type, WalkIn, StringComparison.Ordinal);

    /// <summary>SRS 4.3: IPD charges accumulate on one open bill until discharge.</summary>
    public static bool BillStaysOpen(string type) =>
        string.Equals(type, Inpatient, StringComparison.Ordinal);

    /// <summary>
    /// Where a new visit of this type starts.
    /// </summary>
    /// <remarks>
    /// TRIAGE BY DEFAULT, AND SKIPPING IT IS ASKED FOR — not inferred from the
    /// type. The cloud reads a <c>skip_triage</c> flag and honours it only for a
    /// walk-in; deciding it from the type alone would send every walk-in past
    /// triage, which is the opposite of what 4.3 says ("MAY skip").
    /// </remarks>
    public static string FirstQueue(string type, bool skipTriage = false) =>
        skipTriage && MaySkipTriage(type)
            ? VisitStatus.WaitingDoctor
            : VisitStatus.WaitingTriage;
}
