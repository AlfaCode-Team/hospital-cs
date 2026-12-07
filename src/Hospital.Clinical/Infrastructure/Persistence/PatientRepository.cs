using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data;

namespace Hospital.Clinical.Infrastructure.Persistence;

/// <summary>
/// Patients, in the local replica.
/// </summary>
/// <remarks>
/// EVERY READ EXCLUDES VOIDED AND MERGED ROWS. A patient record is never
/// deleted — it is voided, or merged into another when a duplicate is found —
/// so a query that forgets either returns people who are not there, or returns
/// the same person twice under two numbers. Both of those are how a patient gets
/// treated against the wrong history.
/// </remarks>
public sealed class PatientRepository
{
    private const string Live = "is_voided = 0 AND merged_into_id IS NULL";

    private readonly IDatabasePort _db;

    public PatientRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    public async Task<PatientDto?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            $"SELECT * FROM hms_patients WHERE id = :id AND {Live}",
            new Dictionary<string, object?> { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Map(row);
    }

    /// <summary>
    /// Find by name, phone or patient number.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE TERM IS BOUND, AND THE WILDCARDS ARE ADDED TO THE VALUE, not to the
    /// SQL. A LIKE pattern built by concatenating the term into the statement is
    /// the classic way a search box becomes an injection point.
    /// </para>
    /// <para>
    /// A PATIENT NUMBER IS MATCHED EXACTLY AND FIRST. Receptionists type the
    /// number off the card far more often than they type a name, and a prefix
    /// search on a zero-padded number returns the wrong decade of patients.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<PatientDto>> SearchAsync(
        string term,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var trimmed = term.Trim();

        if (trimmed.Length == 0)
        {
            return [];
        }

        var rows = await _db.QueryAsync(
            $"""
            SELECT * FROM hms_patients
            WHERE {Live}
              AND (
                    patient_no = :exact
                 OR card_no = :exact
                 OR national_id = :exact
                 OR phone LIKE :like
                 OR full_name LIKE :like
              )
            ORDER BY
              CASE WHEN patient_no = :exact THEN 0 ELSE 1 END,
              full_name COLLATE NOCASE
            LIMIT :limit
            """,
            new Dictionary<string, object?>
            {
                ["exact"] = trimmed,

                // Escaping is not needed for '%' and '_' here because a term
                // containing them is a search that returns too much, not a
                // search that does something else.
                ["like"] = "%" + trimmed + "%",
                ["limit"] = Math.Clamp(limit, 1, 200),
            },
            cancellationToken).ConfigureAwait(false);

        var patients = new List<PatientDto>(rows.Count);

        foreach (var row in rows)
        {
            patients.Add(Map(row));
        }

        return patients;
    }

    /// <summary>Insert a patient. Called inside a unit of work.</summary>
    public async Task<PatientDto> InsertAsync(
        string id,
        string patientNo,
        RegisterPatientRequest request,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        var values = stamp.InsertColumns();

        values["id"] = id;
        values["patient_no"] = patientNo;
        values["full_name"] = request.FullName.Trim();
        values["sex"] = Blank(request.Sex);
        values["dob"] = Blank(request.Dob);
        values["age_years"] = request.AgeYears;
        values["phone"] = Blank(request.Phone);
        values["address"] = Blank(request.Address);
        values["next_of_kin_name"] = Blank(request.NextOfKinName);
        values["next_of_kin_phone"] = Blank(request.NextOfKinPhone);
        values["national_id"] = Blank(request.NationalId);
        values["notes"] = Blank(request.Notes);

        var columns = new List<string>(values.Keys);
        var names = string.Join(", ", columns.ConvertAll(c => "\"" + c + "\""));
        var binds = string.Join(", ", columns.ConvertAll(c => ":" + c));

        await _db.ExecuteAsync(
            $"INSERT INTO hms_patients ({names}) VALUES ({binds})",
            values,
            cancellationToken).ConfigureAwait(false);

        return new PatientDto
        {
            Id = id,
            PatientNo = patientNo,
            FullName = request.FullName.Trim(),
            Sex = request.Sex,
            Dob = request.Dob,
            AgeYears = request.AgeYears,
            Phone = request.Phone,
            Address = request.Address,
            NationalId = request.NationalId,
            NextOfKinName = request.NextOfKinName,
            NextOfKinPhone = request.NextOfKinPhone,
            Notes = request.Notes,
            CreatedAt = stamp.At,
            UpdatedAt = stamp.At,
        };
    }

    /// <summary>Apply a set of column changes. Called inside a unit of work.</summary>
    /// <returns>How many rows changed — zero means the patient is gone or merged.</returns>
    public async Task<int> UpdateAsync(
        string id,
        IReadOnlyDictionary<string, object?> columns,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        if (columns.Count == 0)
        {
            return 0;
        }

        var values = stamp.UpdateColumns();

        foreach (var (column, value) in columns)
        {
            // THE COLUMN NAMES ARE NOT BOUND, SO THEY ARE CHECKED. They come
            // from UpdatePatientRequest.Columns() and nowhere else, but the whole
            // point of a guard is that it holds when a second caller appears.
            if (!Editable.Contains(column))
            {
                throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                    $"\"{column}\" is not a patient detail this node edits.");
            }

            values[column] = value;
        }

        values["where_id"] = id;

        var assignments = new List<string>();

        foreach (var key in values.Keys)
        {
            if (!string.Equals(key, "where_id", StringComparison.Ordinal))
            {
                assignments.Add($"\"{key}\" = :{key}");
            }
        }

        return await _db.ExecuteAsync(
            $"UPDATE hms_patients SET {string.Join(", ", assignments)} WHERE id = :where_id AND {Live}",
            values,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Every column an edit may touch.
    /// </summary>
    /// <remarks>
    /// THE SAME TEN FIELDS THE CLOUD ACCEPTS, and deliberately not the whole
    /// table. <c>hms_patients</c> also carries <c>occupation</c>,
    /// <c>blood_group</c>, <c>photo_path</c>, <c>fingerprint_template</c> and
    /// half a dozen more — but the cloud's own <c>PatientService::columnsFrom()</c>
    /// does not read them, so a node that collected them would be writing data
    /// the hospital's own API drops on the way back down. They are columns
    /// waiting for a feature, on both sides.
    /// </remarks>
    private static readonly HashSet<string> Editable = new(StringComparer.Ordinal)
    {
        "full_name", "sex", "dob", "age_years", "phone", "address",
        "next_of_kin_name", "next_of_kin_phone", "national_id", "notes",
    };

    /// <summary>
    /// An empty string as NULL.
    /// </summary>
    /// <remarks>
    /// A form posts "" for a field nobody filled in, and "" is a VALUE: it
    /// satisfies a NOT NULL check, it is not found by <c>IS NULL</c>, and on a
    /// unique index two blank national-id numbers collide with each other. NULL
    /// is what "not given" means.
    /// </remarks>
    private static object? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static PatientDto Map(IDataRow row) => new()
    {
        Id = row.Field<string>("id") ?? "",
        PatientNo = row.Field<string>("patient_no") ?? "",
        FullName = row.Field<string>("full_name") ?? "",
        Sex = row.Field<string>("sex"),
        Dob = row.Field<string>("dob"),

        // Nullable: a record with a date of birth and no age column is normal,
        // and 0 would read as a newborn.
        AgeYears = row["age_years"] is null ? null : row.Field<int>("age_years"),
        Phone = row.Field<string>("phone"),
        Address = row.Field<string>("address"),
        NationalId = row.Field<string>("national_id"),
        NextOfKinName = row.Field<string>("next_of_kin_name"),
        NextOfKinPhone = row.Field<string>("next_of_kin_phone"),
        Notes = row.Field<string>("notes"),
        CreatedAt = row.Field<string>("created_at") ?? "",
        UpdatedAt = row.Field<string>("updated_at") ?? "",
    };
}
