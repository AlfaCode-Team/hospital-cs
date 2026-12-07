using System;
using System.Collections.Generic;

namespace Hospital.Clinical.Domain;

/// <summary>One measurement that fell outside its window.</summary>
/// <param name="Field">The measurement, named as the column is.</param>
/// <param name="Value">What was recorded.</param>
/// <param name="Low">The bottom of the window, inclusive.</param>
/// <param name="High">The top of the window, inclusive.</param>
/// <param name="Direction">"low" or "high".</param>
public sealed record VitalFlag(string Field, double Value, double Low, double High, string Direction);

/// <summary>
/// The triage measurements, the BMI derived from two of them, and which of them
/// a screen should show in a warning colour.
/// </summary>
/// <remarks>
/// <para>
/// NOTHING HERE DIAGNOSES. A flag means "outside the range this hospital
/// configured", and the clinician reads the number, not the colour. That is why
/// an out-of-range value is never REFUSED — a temperature of 41 is exactly the
/// reading triage most needs to record, and a form that rejects it is a form
/// that loses the emergency.
/// </para>
/// <para>
/// Mirrors <c>hkm-plugin-hospital/Domain/Services/VitalSigns.php</c>, including
/// the default windows. <c>VitalsTests</c> pins the arithmetic.
/// </para>
/// </remarks>
public static class VitalSigns
{
    /// <summary>
    /// The default windows, each [low, high] inclusive.
    /// </summary>
    /// <remarks>
    /// ORDINARY ADULT REFERENCE VALUES, to be tuned per hospital rather than
    /// trusted as shipped. The cloud lets an administrator edit them; this node
    /// does not hold that setting yet, so it uses the same defaults and says so
    /// rather than inventing its own.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, (double Low, double High)> DefaultRanges =
        new Dictionary<string, (double, double)>(StringComparer.Ordinal)
        {
            ["temperature"] = (36.1, 37.5),     // °C
            ["bp_systolic"] = (90.0, 140.0),    // mmHg
            ["bp_diastolic"] = (60.0, 90.0),    // mmHg
            ["pulse"] = (60.0, 100.0),          // bpm
            ["resp_rate"] = (12.0, 20.0),       // per minute
            ["spo2"] = (95.0, 100.0),           // %
            ["blood_sugar"] = (4.0, 7.8),       // mmol/L
        };

    /// <summary>
    /// BMI from weight in kilograms and height in CENTIMETRES.
    /// </summary>
    /// <remarks>
    /// NULL WHEN EITHER IS MISSING OR ZERO, never 0.0 — a zero would be read as
    /// a measurement, and "BMI 0" on a chart is worse than no BMI at all. The
    /// centimetres-to-metres conversion is the single thing this method exists
    /// to never get wrong twice; the rounding to one decimal matches the cloud
    /// so the same two numbers do not produce two different BMIs.
    /// </remarks>
    public static double? Bmi(double? weightKg, double? heightCm)
    {
        if (weightKg is not > 0.0 || heightCm is not > 0.0)
        {
            return null;
        }

        var metres = heightCm.Value / 100.0;

        return Math.Round(weightKg.Value / (metres * metres), 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Which recorded measurements fall outside their window.
    /// </summary>
    /// <remarks>
    /// A MISSING MEASUREMENT IS NOT A FLAG. Triage records what it took; a
    /// blood sugar nobody measured must not appear as "low", which is how a
    /// null read as zero would present itself.
    /// </remarks>
    public static IReadOnlyList<VitalFlag> Abnormal(
        IReadOnlyDictionary<string, double?> measurements,
        IReadOnlyDictionary<string, (double Low, double High)>? ranges = null)
    {
        ranges ??= DefaultRanges;

        var flags = new List<VitalFlag>();

        foreach (var (field, window) in DefaultRanges)
        {
            if (!measurements.TryGetValue(field, out var value) || value is null)
            {
                continue;
            }

            var (low, high) = ranges.TryGetValue(field, out var custom) ? custom : window;

            if (value < low)
            {
                flags.Add(new VitalFlag(field, value.Value, low, high, "low"));
            }
            else if (value > high)
            {
                flags.Add(new VitalFlag(field, value.Value, low, high, "high"));
            }
        }

        return flags;
    }
}

/// <summary>
/// The closed vocabularies on the extended triage columns.
/// </summary>
/// <remarks>
/// <para>
/// FROM THE TENANT MIGRATION that created them —
/// <c>2026_12_01_000007_create_hms_clinical_extras.php</c> — and not from
/// anything this node decided. They are plain TEXT columns on a synced table,
/// so nothing at the database level refuses a value the cloud cannot read; this
/// is that refusal.
/// </para>
/// <para>
/// MUAC, oedema and nutrition status are the IMAM measures: they are how a
/// malnourished child is identified at triage, which is the reason the cloud
/// grew these columns and the reason they are worth carrying offline.
/// </para>
/// </remarks>
public static class TriageVocabulary
{
    /// <summary>none | mild | moderate | severe.</summary>
    public static IReadOnlyList<string> Oedema => ["none", "mild", "moderate", "severe"];

    /// <summary>normal | at_risk | moderate_acute | severe_acute.</summary>
    public static IReadOnlyList<string> NutritionStatus =>
        ["normal", "at_risk", "moderate_acute", "severe_acute"];

    /// <summary>emergency | priority | queue — the triage sort, not the visit type.</summary>
    public static IReadOnlyList<string> Category => ["emergency", "priority", "queue"];

    public static bool IsOedema(string value) => Contains(Oedema, value);

    public static bool IsNutritionStatus(string value) => Contains(NutritionStatus, value);

    public static bool IsCategory(string value) => Contains(Category, value);

    /// <summary>Human wording, for a screen and for a flag's explanation.</summary>
    public static string Label(string value) =>
        value switch
        {
            "none" => "None",
            "mild" => "Mild",
            "moderate" => "Moderate",
            "severe" => "Severe",
            "normal" => "Normal",
            "at_risk" => "At risk",
            "moderate_acute" => "Moderate acute malnutrition",
            "severe_acute" => "Severe acute malnutrition",
            "emergency" => "Emergency",
            "priority" => "Priority",
            "queue" => "Queue",
            _ => value,
        };

    private static bool Contains(IReadOnlyList<string> allowed, string value)
    {
        foreach (var one in allowed)
        {
            if (string.Equals(one, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
