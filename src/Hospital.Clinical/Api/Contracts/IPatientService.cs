using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Api.Contracts;

/// <summary>What a receptionist types to register someone.</summary>
public sealed record RegisterPatientRequest
{
    public string FullName { get; init; } = "";

    public string? Sex { get; init; }

    /// <summary>'yyyy-MM-dd'. Either this or <see cref="AgeYears"/>.</summary>
    public string? Dob { get; init; }

    public int? AgeYears { get; init; }

    public string? Phone { get; init; }

    public string? Address { get; init; }

    public string? NextOfKinName { get; init; }

    public string? NextOfKinPhone { get; init; }

    public string? NationalId { get; init; }

    public string? Notes { get; init; }

    /// <summary>
    /// Validate, returning field to message.
    /// </summary>
    /// <remarks>
    /// AGE OR DATE OF BIRTH, AND AT LEAST ONE OF THEM. A patient record with
    /// neither cannot be used for a paediatric dose, which is the calculation
    /// that most needs it — so this is refused at the door rather than discovered
    /// by a nurse holding a syringe.
    /// </remarks>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(FullName))
        {
            errors["fullName"] = "A patient needs a name.";
        }
        else if (FullName.Trim().Length < 2)
        {
            errors["fullName"] = "That name is too short to be a name.";
        }

        if (Dob is null && AgeYears is null)
        {
            errors["ageYears"] = "Give either a date of birth or an age in years.";
        }

        if (AgeYears is < 0 or > 130)
        {
            errors["ageYears"] = "An age in years is between 0 and 130.";
        }

        if (Dob is { Length: > 0 }
            && !System.DateOnly.TryParseExact(Dob, "yyyy-MM-dd", out _))
        {
            errors["dob"] = "A date of birth is written yyyy-MM-dd.";
        }

        if (Sex is { Length: > 0 } sex
            && sex is not ("male" or "female" or "other"))
        {
            errors["sex"] = "Sex is male, female or other.";
        }

        return errors;
    }
}

/// <summary>A patient, as a screen shows one.</summary>
public sealed record PatientDto
{
    public string Id { get; init; } = "";

    public string PatientNo { get; init; } = "";

    public string FullName { get; init; } = "";

    public string? Sex { get; init; }

    public string? Dob { get; init; }

    public int? AgeYears { get; init; }

    public string? Phone { get; init; }

    public string? Address { get; init; }

    public string? NationalId { get; init; }

    /// <remarks>
    /// ON THE DTO BECAUSE AN EDIT FORM HAS TO SHOW THEM BACK. A field the screen
    /// can write but cannot read comes back blank in the form, and saving then
    /// erases whatever was there — the user having touched nothing.
    /// </remarks>
    public string? NextOfKinName { get; init; }

    public string? NextOfKinPhone { get; init; }

    public string? Notes { get; init; }

    public string CreatedAt { get; init; } = "";

    public string UpdatedAt { get; init; } = "";
}

/// <summary>
/// Correcting a patient's details — FR-1.6.
/// </summary>
/// <remarks>
/// <para>
/// THREE STATES PER FIELD, AND THE SPELLING MATTERS: <c>null</c> (or absent from
/// the JSON) means LEAVE IT ALONE, an empty string means CLEAR IT, and anything
/// else means set it. The cloud distinguishes these with
/// <c>array_key_exists</c>, which C# records cannot do — a missing JSON property
/// and an explicit <c>null</c> both arrive as <c>null</c>.
/// </para>
/// <para>
/// So the convention is the contract, and the choice of which way round is not
/// arbitrary: a partial update that sent only <c>phone</c> must not blank the
/// address, because that is the shape every "fix one typo" call has. Clearing a
/// field is the rarer act and gets the explicit value.
/// </para>
/// </remarks>
public sealed record UpdatePatientRequest
{
    public string Id { get; init; } = "";

    public string? FullName { get; init; }

    public string? Sex { get; init; }

    public string? Dob { get; init; }

    public int? AgeYears { get; init; }

    public string? Phone { get; init; }

    public string? Address { get; init; }

    public string? NextOfKinName { get; init; }

    public string? NextOfKinPhone { get; init; }

    public string? NationalId { get; init; }

    public string? Notes { get; init; }

    /// <summary>Why — kept in the audit line, because FR-1.6 says "with an audit trail".</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The columns this request actually changes, keyed as the table spells them.
    /// </summary>
    /// <remarks>
    /// EMPTY IS A LEGITIMATE ANSWER and the service returns the patient
    /// unchanged rather than refusing. A form submitted with nothing edited is a
    /// person checking they had not edited anything.
    /// </remarks>
    public IReadOnlyDictionary<string, object?> Columns()
    {
        var columns = new Dictionary<string, object?>(10, StringComparer.Ordinal);

        if (FullName is not null)
        {
            columns["full_name"] = FullName.Trim();
        }

        Set(columns, "sex", Sex);
        Set(columns, "phone", Phone);
        Set(columns, "address", Address);
        Set(columns, "next_of_kin_name", NextOfKinName);
        Set(columns, "next_of_kin_phone", NextOfKinPhone);
        Set(columns, "national_id", NationalId);
        Set(columns, "notes", Notes);

        if (Dob is not null)
        {
            columns["dob"] = Dob.Length == 0 ? null : Dob;
        }

        if (AgeYears is not null)
        {
            columns["age_years"] = AgeYears;
        }

        return columns;
    }

    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(Id))
        {
            errors["id"] = "Which patient?";
        }

        // A NAME MAY BE CORRECTED BUT NOT REMOVED. "" clears every other field;
        // on a name it would leave a record nobody can identify, which is worse
        // than the typo being corrected.
        if (FullName is not null && FullName.Trim().Length < 2)
        {
            errors["fullName"] = "That name is too short to be a name.";
        }

        if (AgeYears is < 0 or > 130)
        {
            errors["ageYears"] = "An age in years is between 0 and 130.";
        }

        if (Dob is { Length: > 0 } && !System.DateOnly.TryParseExact(Dob, "yyyy-MM-dd", out _))
        {
            errors["dob"] = "A date of birth is written yyyy-MM-dd.";
        }

        if (Sex is { Length: > 0 } sex && sex is not ("male" or "female" or "other"))
        {
            errors["sex"] = "Sex is male, female or other.";
        }

        if (Notes is { Length: > 2000 })
        {
            errors["notes"] = "Notes are at most 2000 characters.";
        }

        return errors;
    }

    /// <summary>"" clears, null leaves alone — see the class note.</summary>
    private static void Set(Dictionary<string, object?> columns, string column, string? value)
    {
        if (value is null)
        {
            return;
        }

        var trimmed = value.Trim();

        columns[column] = trimmed.Length == 0 ? null : trimmed;
    }
}

public interface IPatientService
{
    /// <summary>Register a patient and issue a patient number.</summary>
    Task<PatientDto> RegisterAsync(
        RegisterPatientRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>Find patients by name, phone or patient number.</summary>
    Task<IReadOnlyList<PatientDto>> SearchAsync(
        string term,
        Caller caller,
        int limit = 25,
        CancellationToken cancellationToken = default);

    Task<PatientDto?> FindAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Correct a patient's details — FR-1.6.
    /// </summary>
    /// <remarks>
    /// THIS NODE COULD NOT DO IT AT ALL BEFORE. A misspelled name, a wrong date
    /// of birth or a phone number typed from the wrong line was permanent here,
    /// and the only remedy was to register the person again — which creates the
    /// duplicate the whole of FR-1.3 exists to prevent.
    /// </remarks>
    Task<PatientDto> UpdateAsync(
        UpdatePatientRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);
}
