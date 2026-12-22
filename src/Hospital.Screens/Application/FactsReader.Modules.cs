using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Screens.Api.Contracts;

namespace Hospital.Screens.Application;

/// <summary>The department screens: morbidity, maternity figures, mobile money, DHIS2.</summary>
public sealed partial class FactsReader
{
    // ── Morbidity — the cloud's GET /coding/morbidity ────────────────────

    /// <summary>The 22 ICD-10 chapters in WHO order, which is the order they are listed in.</summary>
    internal static readonly (string Chapter, string Title)[] Icd10Chapters =
    [
        ("I", "Certain infectious and parasitic diseases"),
        ("II", "Neoplasms"),
        ("III", "Diseases of the blood and blood-forming organs"),
        ("IV", "Endocrine, nutritional and metabolic diseases"),
        ("V", "Mental and behavioural disorders"),
        ("VI", "Diseases of the nervous system"),
        ("VII", "Diseases of the eye and adnexa"),
        ("VIII", "Diseases of the ear and mastoid process"),
        ("IX", "Diseases of the circulatory system"),
        ("X", "Diseases of the respiratory system"),
        ("XI", "Diseases of the digestive system"),
        ("XII", "Diseases of the skin and subcutaneous tissue"),
        ("XIII", "Diseases of the musculoskeletal system and connective tissue"),
        ("XIV", "Diseases of the genitourinary system"),
        ("XV", "Pregnancy, childbirth and the puerperium"),
        ("XVI", "Certain conditions originating in the perinatal period"),
        ("XVII", "Congenital malformations, deformations and chromosomal abnormalities"),
        ("XVIII", "Symptoms, signs and abnormal clinical and laboratory findings"),
        ("XIX", "Injury, poisoning and certain other consequences of external causes"),
        ("XX", "External causes of morbidity and mortality"),
        ("XXI", "Factors influencing health status and contact with health services"),
        ("XXII", "Codes for special purposes"),
    ];

    /// <remarks>
    /// THE CLOUD'S Morbidity::shape, PORTED AS IT IS: cases per code with the
    /// distinct patients beside them, codes busiest first, chapters in WHO
    /// order. Patients are never summed into a chapter — one patient with two
    /// codes is one patient twice — and a diagnosis with no recognised chapter
    /// still counts in the total, exactly as upstairs.
    /// </remarks>
    private async Task<Figures> MorbidityAsync(ListQuery query, CancellationToken cancellationToken)
    {
        var (from, to) = Range(query);

        var rows = await RowsAsync(
            "SELECT d.icd10_chapter AS chapter, d.icd10_code AS code, MAX(d.icd10_title) AS title,"
            + " COUNT(*) AS cases, COUNT(DISTINCT v.patient_id) AS patients"
            + " FROM hms_diagnoses d INNER JOIN hms_visits v ON v.id = d.visit_id"
            + " WHERE d.is_voided = 0 AND d.branch_id = :branch AND v.is_voided = 0"
            + " AND v.created_at >= :from AND v.created_at < :to"
            + " AND d.certainty <> 'ruled_out'"
            + " GROUP BY d.icd10_chapter, d.icd10_code",
            Bind(("from", StartOf(from)), ("to", EndOf(to))),
            cancellationToken).ConfigureAwait(false);

        var total = rows.Sum(row => Long(row["cases"]));
        var chapters = new List<object?>();

        foreach (var (chapter, title) in Icd10Chapters)
        {
            var codes = rows
                .Where(row => string.Equals(Convert.ToString(row["chapter"], CultureInfo.InvariantCulture), chapter, StringComparison.Ordinal))
                .OrderByDescending(row => Long(row["cases"]))
                .ThenBy(row => Convert.ToString(row["code"], CultureInfo.InvariantCulture), StringComparer.Ordinal)
                .Select(row => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["code"] = row["code"],
                    ["title"] = row["title"],
                    ["cases"] = Long(row["cases"]),
                    ["patients"] = Long(row["patients"]),
                })
                .ToList();

            if (codes.Count == 0)
            {
                continue;
            }

            chapters.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["chapter"] = chapter,
                ["title"] = title,
                ["cases"] = codes.Sum(code => (long)((Dictionary<string, object?>)code!)["cases"]!),
                ["codes"] = codes,
            });
        }

        return Over(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["total_cases"] = total,
            ["chapters"] = chapters,
        }, from, to);
    }

    // ── Maternity figures — the cloud's GET /maternity/indicators ────────

    /// <remarks>
    /// CONTACT, DELIVERY AND BIRTH TIMES ARE TYPED BY A MIDWIFE, in the
    /// hospital's own time, so they are compared as typed: the contact date is
    /// a date and inclusive, the delivery and birth times are half-open on the
    /// local day.
    /// </remarks>
    private async Task<Figures> MaternityAsync(ListQuery query, CancellationToken cancellationToken)
    {
        var (from, to) = Range(query);
        var dates = Bind(("from", Text(from)), ("to", Text(to)));
        var times = Bind(("from", Text(from) + " 00:00:00"), ("to", Text(to.AddDays(1)) + " 00:00:00"));

        var anc = await RowsAsync(
            "SELECT a.contact_no, COUNT(*) AS n FROM hms_anc_visits a"
            + " WHERE a.is_voided = 0 AND a.branch_id = :branch"
            + " AND a.contact_date >= :from AND a.contact_date <= :to"
            + " GROUP BY a.contact_no ORDER BY a.contact_no ASC",
            dates,
            cancellationToken).ConfigureAwait(false);

        var modes = await RowsAsync(
            "SELECT d.mode, COUNT(*) AS n FROM hms_deliveries d"
            + " WHERE d.is_voided = 0 AND d.branch_id = :branch"
            + " AND d.delivered_at >= :from AND d.delivered_at < :to"
            + " GROUP BY d.mode ORDER BY d.mode ASC",
            times,
            cancellationToken).ConfigureAwait(false);

        var outcomes = await RowsAsync(
            "SELECT b.outcome, COUNT(*) AS n FROM hms_births b"
            + " WHERE b.is_voided = 0 AND b.branch_id = :branch"
            + " AND b.birth_at >= :from AND b.birth_at < :to"
            + " GROUP BY b.outcome ORDER BY b.outcome ASC",
            times,
            cancellationToken).ConfigureAwait(false);

        var lowWeight = await CountAsync(
            "SELECT COUNT(*) FROM hms_births b"
            + " WHERE b.is_voided = 0 AND b.branch_id = :branch"
            + " AND b.outcome IN ('live_birth', 'neonatal_death')"
            + " AND b.birth_weight_g IS NOT NULL AND b.birth_weight_g < 2500"
            + " AND b.birth_at >= :from AND b.birth_at < :to",
            times,
            cancellationToken).ConfigureAwait(false);

        var maternalDeaths = await CountAsync(
            "SELECT COUNT(*) FROM hms_deliveries d"
            + " WHERE d.is_voided = 0 AND d.branch_id = :branch AND d.maternal_outcome = 'died'"
            + " AND d.delivered_at >= :from AND d.delivered_at < :to",
            times,
            cancellationToken).ConfigureAwait(false);

        static List<object?> Counted(List<Dictionary<string, object?>> rows, string key) =>
            rows.Select(row => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [key] = key == "contact_no" ? Long(row[key]) : row[key],
                ["count"] = Long(row["n"]),
            }).ToList();

        return Over(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["totals"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["deliveries"] = modes.Sum(row => Long(row["n"])),
                ["births"] = outcomes.Sum(row => Long(row["n"])),
                ["lowBirthWeightLive"] = lowWeight,
                ["maternalDeaths"] = maternalDeaths,
            },
            ["ancByContactNumber"] = Counted(anc, "contact_no"),
            ["deliveriesByMode"] = Counted(modes, "mode"),
            ["birthsByOutcome"] = Counted(outcomes, "outcome"),
        }, from, to);
    }

    // ── Mobile money reconciliation — the cloud's GET /momo/reconciliation ─

    /// <remarks>
    /// "UNMATCHED" IS MONEY THE PROVIDER CONFIRMED THAT NO LIVE PAYMENT TOOK:
    /// no payment id, a payment this node does not hold, or one since voided.
    /// The rows show what a cashier needs to chase them — not the provider's
    /// raw callback, which the cloud's <c>t.*</c> also carries.
    /// </remarks>
    private async Task<Figures> MomoAsync(ListQuery query, CancellationToken cancellationToken)
    {
        var (from, to) = Range(query);
        var window = Bind(("from", StartOf(from)), ("to", EndOf(to)));
        const string Live = " t.is_voided = 0 AND t.branch_id = :branch"
            + " AND t.initiated_at >= :from AND t.initiated_at < :to";
        const string Unmatched = " FROM hms_momo_transactions t"
            + " LEFT JOIN hms_payments pay ON pay.id = t.payment_id AND pay.is_voided = 0"
            + " WHERE" + Live + " AND t.status = 'successful' AND pay.id IS NULL";

        var totals = await RowsAsync(
            "SELECT t.provider, t.status, COUNT(*) AS n, COALESCE(SUM(t.amount), 0) AS amount"
            + " FROM hms_momo_transactions t WHERE" + Live
            + " GROUP BY t.provider, t.status ORDER BY t.provider, t.status",
            window,
            cancellationToken).ConfigureAwait(false);

        var waiting = await RowsAsync(
            "SELECT COUNT(*) AS n, COALESCE(SUM(t.amount), 0) AS amount" + Unmatched,
            window,
            cancellationToken).ConfigureAwait(false);

        var rows = await RowsAsync(
            "SELECT t.id, t.our_reference, t.provider, t.payer_phone, t.amount, t.currency,"
            + " t.initiated_at, t.settled_at, t.status_message" + Unmatched
            + " ORDER BY t.settled_at ASC, t.initiated_at ASC, t.rev ASC, t.id ASC LIMIT 200",
            window,
            cancellationToken).ConfigureAwait(false);

        foreach (var total in totals)
        {
            total["n"] = Long(total["n"]);
            total["amount"] = Long(total["amount"]);
        }

        var head = waiting.Count > 0 ? waiting[0] : new Dictionary<string, object?>();

        return Over(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["unmatched_count"] = Long(head.GetValueOrDefault("n")),
            ["unmatched_amount"] = Long(head.GetValueOrDefault("amount")),
            ["totals"] = totals.Cast<object?>().ToList(),
            ["unmatched"] = rows.Cast<object?>().ToList(),
        }, from, to);
    }

    // ── DHIS2 connection — the cloud's GET /dhis2/connection ─────────────

    /// <remarks>
    /// THE CREDENTIAL IS NEVER READ. The columns are named, so the encrypted
    /// secret cannot reach this answer even by a later <c>SELECT *</c>. The
    /// table is not synced to branches, so a node normally has nothing here,
    /// and says where the connection is set up instead.
    /// </remarks>
    private async Task<Figures> Dhis2Async(CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT c.base_url, c.auth_mode, c.username, c.secret_hint, c.is_active, c.updated_at"
            + " FROM hms_dhis2_connections c WHERE c.is_voided = 0 AND c.branch_id = :branch"
            + " ORDER BY c.created_at ASC, c.rev ASC, c.id ASC LIMIT 1",
            Bind(),
            cancellationToken).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["configured"] = false,
                ["note"] = "The DHIS2 connection is set up and kept in the cloud, where the returns are sent from.",
            });
        }

        var row = rows[0];

        return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["configured"] = true,
            ["base_url"] = row["base_url"],
            ["auth_mode"] = row["auth_mode"],
            ["username"] = row["username"],
            ["secret_hint"] = row["secret_hint"],
            ["is_active"] = Long(row["is_active"]) != 0,
            ["updated_at"] = row["updated_at"],
        });
    }
}
