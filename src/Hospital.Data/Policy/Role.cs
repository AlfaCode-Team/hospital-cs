using System;
using System.Collections.Generic;

namespace Hospital.Data.Policy;

/// <summary>
/// The thirteen roles the cloud issues — SRS 3.1's eight, plus the five the
/// December 2026 departments brought with them.
/// </summary>
/// <remarks>
/// <para>
/// STRINGS, AND THE CLOUD'S STRINGS. A role reaches this node on the sign-in
/// answer and is stored in <c>hms_user_roles.role</c>, a synced table — so the
/// spelling is a wire format, not a local choice. Source:
/// <c>hkm-plugin-hospital/Domain/ValueObjects/Role.php</c>.
/// </para>
/// <para>
/// THIS NODE DOES NOT ENFORCE A PERMISSION MATRIX and this file does not change
/// that. It exists for the handful of decisions the SRS attaches to a role
/// rather than to a permission — chiefly 4.2's manual send — and for labelling.
/// Anything finer-grained is the cloud's.
/// </para>
/// <para>
/// ONE PERSON MAY HOLD SEVERAL (3.1, last line), so every check here takes a
/// collection and never a single value.
/// </para>
/// </remarks>
public static class Role
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Cashier = "cashier";
    public const string Triage = "triage";
    public const string Nurse = "nurse";
    public const string Doctor = "doctor";
    public const string Lab = "lab";
    public const string Pharmacy = "pharmacy";

    // ── THE DEPARTMENTS ADDED IN DECEMBER 2026 ──────────────────────────────
    //
    // WHY A BRANCH NODE CARRIES ROLES IT HAS NO SCREENS FOR. None of these five
    // runs a department from this console — there is no theatre list here and no
    // ANC register. But a midwife and a records officer do the SAME front-desk
    // work everybody else does: they register a patient, open a visit and read a
    // queue, and the matrix gives them exactly that.
    //
    // Leaving them out did not make them harmless, it made them INVISIBLE: an
    // unknown role is granted nothing (see PermissionMatrix.ForRole), so a
    // records officer — whom the cloud trusts with 'A' on patients, i.e. the
    // registration desk itself — signed in at a branch and found every tab gone
    // but "This node". Measured against a live cloud on 14 December 2026.
    public const string Radiographer = "radiographer";
    public const string Midwife = "midwife";
    public const string Theatre = "theatre";
    public const string BloodBank = "bloodbank";
    public const string Records = "records";

    public static IReadOnlyList<string> All =>
        [
            Owner, Admin, Cashier, Triage, Nurse, Doctor, Lab, Pharmacy,
            Radiographer, Midwife, Theatre, BloodBank, Records,
        ];

    public static bool Exists(string role) =>
        role is Owner or Admin or Cashier or Triage or Nurse or Doctor or Lab or Pharmacy
            or Radiographer or Midwife or Theatre or BloodBank or Records;

    /// <summary>Who may approve a void or unlock a user — SRS 3.4, FR-8.5.</summary>
    /// <summary>
    /// Who reads every branch, not just this one — <c>Role::seesEveryBranch()</c>.
    /// </summary>
    /// <remarks>
    /// THE OWNER, AND ONLY THE OWNER. It decides the default <c>Scope</c> of
    /// every cell in <see cref="PermissionMatrix"/>, so widening it by one role
    /// would quietly give that role every branch's takings.
    /// </remarks>
    public static bool SeesEveryBranch(string role) =>
        string.Equals(role, Owner, StringComparison.Ordinal);

    public static bool IsAdministrative(string role) => role is Owner or Admin;

    public static bool AnyAdministrative(IEnumerable<string>? roles)
    {
        if (roles is null)
        {
            return false;
        }

        foreach (var role in roles)
        {
            if (IsAdministrative(role))
            {
                return true;
            }
        }

        return false;
    }

    public static string Label(string role) =>
        role switch
        {
            Owner => "Owner / Super Admin",
            Admin => "Branch Admin",
            Cashier => "Receptionist / Cashier",
            Triage => "Triage Nurse",
            Nurse => "Nurse",
            Doctor => "Doctor",
            Lab => "Lab Technician",
            Pharmacy => "Pharmacy Attendant",
            _ => role,
        };
}
