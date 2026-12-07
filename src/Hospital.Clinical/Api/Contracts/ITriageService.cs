using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Api.Contracts;

/// <summary>
/// One set of triage measurements, as they are sent in.
/// </summary>
/// <remarks>
/// <para>
/// EVERY MEASUREMENT IS OPTIONAL AND AT LEAST ONE IS REQUIRED. Triage records
/// what it managed to take: a child who will not stand has no height, a queue
/// of forty has no time for a blood sugar. Making any single one mandatory
/// would make the form lie, and the service refuses only the empty set.
/// </para>
/// <para>
/// THE BOUNDS ARE PLAUSIBILITY, NOT CLINICAL JUDGEMENT. They exist to catch a
/// typed digit — 3.65 metres of height, a pulse of 1200 — and nothing more. An
/// alarming but possible reading is accepted and then FLAGGED; see
/// <see cref="VitalSigns"/> for why refusing one would be the wrong behaviour.
/// </para>
/// </remarks>
public sealed record RecordVitalsRequest
{
    public string VisitId { get; init; } = "";

    /// <summary>Kilograms, 0.1–500.</summary>
    public double? Weight { get; init; }

    /// <summary>CENTIMETRES, 10–260. The BMI conversion depends on this unit.</summary>
    public double? Height { get; init; }

    /// <summary>°C, 25–45.</summary>
    public double? Temperature { get; init; }

    public int? BpSystolic { get; init; }

    public int? BpDiastolic { get; init; }

    public int? Pulse { get; init; }

    public int? RespRate { get; init; }

    /// <summary>%, 30–100.</summary>
    public double? Spo2 { get; init; }

    /// <summary>mmol/L, 0.5–60.</summary>
    public double? BloodSugar { get; init; }

    /// <summary>Mid-upper-arm circumference in cm — the IMAM measure.</summary>
    public double? Muac { get; init; }

    /// <summary>none | mild | moderate | severe.</summary>
    public string? Oedema { get; init; }

    /// <summary>normal | at_risk | moderate_acute | severe_acute.</summary>
    public string? NutritionStatus { get; init; }

    public string? NutritionReason { get; init; }

    /// <summary>emergency | priority | queue.</summary>
    public string? TriageCategory { get; init; }

    public bool? HasFever { get; init; }

    public bool? PvBleeding { get; init; }

    public string? Notes { get; init; }

    /// <summary>
    /// What is wrong with this, field by field.
    /// </summary>
    /// <remarks>
    /// ONE PASS, EVERY FIELD. Returning on the first fault would make a nurse
    /// correct a ten-field form one submission at a time.
    /// </remarks>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(VisitId))
        {
            errors["visitId"] = "Which visit?";
        }

        Range(errors, "weight", Weight, 0.1, 500, "kg");
        Range(errors, "height", Height, 10, 260, "cm");
        Range(errors, "temperature", Temperature, 25, 45, "°C");
        Range(errors, "bpSystolic", BpSystolic, 40, 300, "mmHg");
        Range(errors, "bpDiastolic", BpDiastolic, 20, 200, "mmHg");
        Range(errors, "pulse", Pulse, 20, 300, "bpm");
        Range(errors, "respRate", RespRate, 4, 90, "breaths a minute");
        Range(errors, "spo2", Spo2, 30, 100, "%");
        Range(errors, "bloodSugar", BloodSugar, 0.5, 60, "mmol/L");
        Range(errors, "muac", Muac, 5, 60, "cm");

        // A BLOOD PRESSURE IS TWO NUMBERS OR NEITHER. One alone is not a
        // reading, and stored alone it is a value no chart can plot and no
        // threshold can judge.
        if (BpSystolic is null != (BpDiastolic is null))
        {
            errors["bpSystolic"] = "A blood pressure needs both numbers — the top one and the bottom one.";
        }
        else if (BpSystolic is { } top && BpDiastolic is { } bottom && bottom >= top)
        {
            // Not clinical judgement: the two were swapped in the boxes, which
            // is the commonest way a blood pressure is mistyped.
            errors["bpDiastolic"] = "The bottom number must be lower than the top one. Were they swapped?";
        }

        Vocabulary(errors, "oedema", Oedema, Domain.TriageVocabulary.Oedema);
        Vocabulary(errors, "nutritionStatus", NutritionStatus, Domain.TriageVocabulary.NutritionStatus);
        Vocabulary(errors, "triageCategory", TriageCategory, Domain.TriageVocabulary.Category);

        if (Notes is { Length: > 2000 })
        {
            errors["notes"] = "That note is too long — 2000 characters at most.";
        }

        if (NutritionReason is { Length: > 500 })
        {
            errors["nutritionReason"] = "That reason is too long — 500 characters at most.";
        }

        return errors;
    }

    /// <summary>True when nothing at all was measured.</summary>
    public bool IsEmpty =>
        Weight is null && Height is null && Temperature is null
        && BpSystolic is null && BpDiastolic is null && Pulse is null
        && RespRate is null && Spo2 is null && BloodSugar is null
        && Muac is null
        && string.IsNullOrWhiteSpace(Oedema)
        && string.IsNullOrWhiteSpace(NutritionStatus)
        && HasFever is null && PvBleeding is null;

    private static void Range(
        Dictionary<string, string> errors,
        string field,
        double? value,
        double low,
        double high,
        string unit)
    {
        if (value is { } number && (number < low || number > high))
        {
            errors[field] = $"That is not a plausible reading — expected {low:0.##} to {high:0.##} {unit}.";
        }
    }

    private static void Vocabulary(
        Dictionary<string, string> errors,
        string field,
        string? value,
        IReadOnlyList<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        foreach (var one in allowed)
        {
            if (one == value)
            {
                return;
            }
        }

        errors[field] = "Expected one of: " + string.Join(", ", allowed) + ".";
    }
}

/// <summary>One recorded set of vitals, as a screen reads it.</summary>
public sealed record VitalsDto
{
    public string Id { get; init; } = "";

    public string VisitId { get; init; } = "";

    public double? Weight { get; init; }

    public double? Height { get; init; }

    /// <summary>Computed by the server from weight and height. Never sent in.</summary>
    public double? Bmi { get; init; }

    public double? Temperature { get; init; }

    public int? BpSystolic { get; init; }

    public int? BpDiastolic { get; init; }

    public int? Pulse { get; init; }

    public int? RespRate { get; init; }

    public double? Spo2 { get; init; }

    public double? BloodSugar { get; init; }

    public double? Muac { get; init; }

    public string? Oedema { get; init; }

    public string? NutritionStatus { get; init; }

    public string? NutritionReason { get; init; }

    public string? TriageCategory { get; init; }

    public bool? HasFever { get; init; }

    public bool? PvBleeding { get; init; }

    public string? Notes { get; init; }

    public string RecordedAt { get; init; } = "";

    public string? RecordedBy { get; init; }

    /// <summary>
    /// Which of these fall outside the hospital's windows.
    /// </summary>
    /// <remarks>
    /// COMPUTED ON READ, NOT STORED. The cloud does the same, for the reason
    /// named there: changing a threshold must re-colour the history too, and a
    /// stored flag would leave yesterday's chart judged by yesterday's rule
    /// with nothing on screen saying so.
    /// </remarks>
    public IReadOnlyList<Domain.VitalFlag> Abnormal { get; init; } = [];
}

/// <summary>What recording a set of vitals produced.</summary>
/// <remarks>
/// THE VISIT COMES BACK WITH IT, because recording vitals can MOVE the visit
/// (triage → the doctor) and a screen that did not get the new status would
/// still be offering the old queue's buttons.
/// </remarks>
public sealed record TriageResult
{
    public VitalsDto Vitals { get; init; } = new();

    public VisitDto Visit { get; init; } = new();

    /// <summary>True when recording these vitals sent the patient on.</summary>
    public bool MovedOn { get; init; }
}

public interface ITriageService
{
    /// <summary>Record one set of measurements against a visit.</summary>
    Task<TriageResult> RecordAsync(
        RecordVitalsRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>Every set recorded on a visit, newest first.</summary>
    Task<IReadOnlyList<VitalsDto>> HistoryAsync(
        string visitId,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Void a set of vitals that should not have been recorded.
    /// </summary>
    /// <remarks>
    /// THE ONLY WAY TO UNDO ANYTHING IN THIS TABLE. Vitals are append-only, so
    /// a set typed onto the wrong patient cannot be edited away — and until this
    /// existed it could not be removed either, while every read and the queue's
    /// own urgency sort went on honouring it.
    /// </remarks>
    Task<TriageResult> VoidAsync(
        VoidVitalsRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);
}

/// <summary>Taking back a set of vitals.</summary>
public sealed record VoidVitalsRequest
{
    public string Id { get; init; } = "";

    /// <summary>
    /// Why. REQUIRED, not optional.
    /// </summary>
    /// <remarks>
    /// A voided clinical reading with no reason is indistinguishable from a
    /// mistake made twice, and this is the field the person who finds it
    /// tomorrow actually reads. The cloud requires one on every void it has
    /// (<c>Input::reason</c>); so does this.
    /// </remarks>
    public string Reason { get; init; } = "";

    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(Id))
        {
            errors["id"] = "Which set of vitals?";
        }

        if (string.IsNullOrWhiteSpace(Reason))
        {
            errors["reason"] = "Say why this reading is being taken back.";
        }
        else if (Reason.Trim().Length < 4)
        {
            errors["reason"] = "Give a reason somebody reading this later can use.";
        }
        else if (Reason.Length > 500)
        {
            errors["reason"] = "A reason is at most 500 characters.";
        }

        return errors;
    }
}
