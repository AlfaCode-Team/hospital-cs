using System;
using System.Collections.Generic;

namespace Hospital.Sync.Domain;

/// <summary>
/// Which tables cross to the cloud, and which rule settles a collision.
/// </summary>
/// <remarks>
/// <para>
/// GENERATED. Do not edit by hand — run <c>tools/sync-catalogue.py</c> against the
/// cloud plugin's <c>SyncCatalogue.php</c>, which is the source. The two must
/// agree exactly: a table in one and not the other is a table that quietly never
/// syncs, and nothing on either side reports it.
/// </para>
/// <para>
/// SRS 7 draws the line twice, and the two halves need opposite rules:
/// </para>
/// <list type="bullet">
///   <item><description>
///     SYNC-6 — "Transactional data (visits, bills, payments, stock movements) is
///     written only by its own branch, so branches cannot conflict with each
///     other." A bill has exactly one author in the world, so there is nothing to
///     resolve.
///   </description></item>
///   <item><description>
///     SYNC-7 — "Shared setup data (catalogs, prices, settings): last write wins,
///     using server timestamp, and the owner's cloud edit wins over a branch edit
///     when both changed the same record." A medicine's price genuinely can
///     conflict, and the owner wins.
///   </description></item>
/// </list>
/// <para>
/// A TABLE NOT IN THIS LIST DOES NOT SYNC, and three of them deliberately do not:
/// </para>
/// <list type="bullet">
///   <item><description>
///     <c>hms_sessions</c> — live logins. Shipping credentials between sites is a
///     way to lose them, and a session on the branch server means nothing in the
///     cloud.
///   </description></item>
///   <item><description>
///     <c>hms_number_sequences</c> — each branch owns its counters (6.3). A cloud
///     copy overwriting one would issue a receipt number twice, which is the
///     single failure 6.3 exists to prevent. This is also what makes offline
///     trading work at all.
///   </description></item>
///   <item><description>
///     <c>hms_pos_carts</c> — a held basket (FR-8.4) belongs to the attendant
///     standing at that till for the next ten minutes.
///   </description></item>
/// </list>
/// </remarks>
public static class SyncCatalogue
{
    /// <summary>
    /// Owner-owned. Flows DOWN from the cloud as well as up — SYNC-3: "shared
    /// data goes down … catalogs and prices set by the owner, user accounts".
    /// </summary>
    public static readonly IReadOnlyList<string> Shared =
    [
        "hms_branches",
        "hms_users",
        "hms_user_roles",
        "hms_settings",
        "hms_services",
        "hms_medicines",
        "hms_lab_tests",
        "hms_lab_test_fields",
        "hms_procedures",
        "hms_price_history",
        "hms_wards",
        "hms_beds",
        "hms_payers",
        "hms_payer_schemes",
        "hms_payer_members",
        "hms_staff_schedules",
        "hms_vendors",
        "hms_stock_locations",
        "hms_accounts",
        "hms_packages",
        "hms_package_items",
        "hms_assets",
        "hms_icd10_codes",
        "hms_imaging_modalities",
        "hms_theatres",
        "hms_blood_donors",
        "hms_blood_component_prices",
        "hms_dhis2_datasets",
        "hms_dhis2_elements",
    ];

    /// <summary>
    /// Branch-owned. Pushed up, never written down.
    /// </summary>
    /// <remarks>
    /// ORDERED SO A BATCH NEVER LANDS A CHILD BEFORE ITS PARENT — patients before
    /// visits, bills before their items and payments. Nothing enforces it at the
    /// database (there are no foreign keys, by design), which is exactly why the
    /// order has to be the thing that is right: a receiver walking the tables in
    /// this order can report a genuinely orphaned row instead of creating one.
    /// </remarks>
    public static readonly IReadOnlyList<string> Transactional =
    [
        "hms_shifts",
        "hms_patients",
        "hms_visits",
        "hms_visit_status_log",
        "hms_vitals",
        "hms_consultations",
        "hms_lab_orders",
        "hms_lab_results",
        "hms_procedure_orders",
        "hms_prescriptions",
        "hms_prescription_items",
        "hms_admissions",
        "hms_bed_assignments",
        "hms_nursing_rounds",
        "hms_medication_administrations",
        "hms_preauthorizations",
        "hms_claims",
        "hms_payer_invoices",
        "hms_appointments",
        "hms_followups",
        "hms_leave_requests",
        "hms_purchase_orders",
        "hms_purchase_order_items",
        "hms_stock_batches",
        "hms_stock_transfers",
        "hms_stock_transfer_items",
        "hms_stock_counts",
        "hms_stock_count_items",
        "hms_journal_entries",
        "hms_journal_lines",
        "hms_vendor_bills",
        "hms_vendor_bill_items",
        "hms_bank_transactions",
        "hms_approval_requests",
        "hms_access_grants",
        "hms_patient_allergies",
        "hms_screenings",
        "hms_referrals",
        "hms_patient_packages",
        "hms_patient_package_usage",
        "hms_messages",
        "hms_message_reads",
        "hms_notices",
        "hms_reminders",
        "hms_sms_messages",
        "hms_asset_services",
        "hms_bills",
        "hms_bill_items",
        "hms_payments",
        "hms_stock_movements",
        "hms_expenses",
        "hms_notifications",
        "hms_print_log",
        "hms_audit_log",
        "hms_diagnoses",
        "hms_imaging_orders",
        "hms_imaging_reports",
        "hms_pregnancies",
        "hms_anc_visits",
        "hms_deliveries",
        "hms_births",
        "hms_postnatal_visits",
        "hms_theatre_cases",
        "hms_theatre_consents",
        "hms_theatre_checklists",
        "hms_theatre_counts",
        "hms_operation_notes",
        "hms_operation_note_amendments",
        "hms_blood_donations",
        "hms_blood_units",
        "hms_blood_requests",
        "hms_crossmatches",
        "hms_transfusions",
        "hms_transfusion_reactions",
        "hms_momo_transactions",
        "hms_dhis2_reports",
        "hms_dhis2_report_values",
    ];

    /// <summary>
    /// Every table that crosses, parents first.
    /// </summary>
    /// <remarks>
    /// AN <c>IReadOnlyList</c> AND NOT AN ARRAY. A public <c>string[]</c> is
    /// writable by anyone holding it, and the ORDER of this one is a correctness
    /// property — see <see cref="Transactional"/>. One consumer sorting it in
    /// place would make every later batch apply children before parents, in this
    /// process only, with nothing to point at.
    /// </remarks>
    public static readonly IReadOnlyList<string> All = [.. Shared, .. Transactional];

    private static readonly HashSet<string> SyncedSet = new(All, StringComparer.Ordinal);

    private static readonly HashSet<string> SharedSet = new(Shared, StringComparer.Ordinal);

    public static bool IsSynced(string table) => SyncedSet.Contains(table);

    public static bool IsShared(string table) => SharedSet.Contains(table);

    /// <summary>
    /// <c>hms_audit_log</c> has no <c>updated_at</c>, no <c>is_voided</c> and no
    /// <c>updated_by</c> — it is append-only (3.4) and nothing ever rewrites a
    /// line of it. Every other table carries the full SRS 6.1 set.
    /// </summary>
    public static bool IsAppendOnly(string table) =>
        string.Equals(table, "hms_audit_log", StringComparison.Ordinal);

    /// <summary>
    /// Guard a table name that is about to be written into SQL.
    /// </summary>
    /// <remarks>
    /// A push names its tables, and a push arrives over the network. The name
    /// cannot be bound as a parameter, so it is checked against this list —
    /// MEMBERSHIP OF A FIXED SET, not a pattern like "starts with hms_" — before
    /// it is concatenated.
    /// </remarks>
    public static string AssertSynced(string table)
    {
        if (!IsSynced(table))
        {
            throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                $"\"{table}\" is not a table this branch synchronises.");
        }

        return table;
    }
}
