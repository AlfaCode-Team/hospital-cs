using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;
using Hospital.Data.Policy;

namespace Hospital.Tests.Unit;

/// <summary>
/// The gate on the doctor's door, and the limits of what a branch may do with it.
/// </summary>
/// <remarks>
/// <para>
/// WHAT THIS CLOSES. The cloud gained a consultation fee and a gate on it on
/// 16 December 2026; this node's schema did not gain the three columns the
/// cloud's own migration says it must, and nothing reported that, because the
/// sync trims a column it does not know off an incoming row rather than
/// rejecting it. The result was a branch that accepted "fee must be paid before
/// the doctor sees the patient" on its own form, dropped it, and then let the
/// doctor in for nothing — while the cloud refused the same patient.
/// </para>
/// <para>
/// THE ASYMMETRY IS DELIBERATE AND IS TESTED AS SUCH. This node ENFORCES a gate
/// and never SETS one, because no action on a branch can raise the bill that
/// makes a fee payable. A gate set here would be a patient refused the doctor
/// and a cashier with nothing to take money against.
/// </para>
/// </remarks>
public static class ConsultationFeeTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("fee", "the arithmetic is the cloud's, including the part payment", async () =>
        {
            await Task.CompletedTask;

            // Nothing was required of this visit — every visit opened before the
            // gate existed, and every consultation given free on purpose.
            Assert.Equal(0L, ConsultationFee.Outstanding(feeRequired: false, consultationFee: 15_000, paid: 0));

            // A FREE CONSULTATION IS CLEARED, even with the tick on.
            Assert.Equal(0L, ConsultationFee.Outstanding(true, 0, 0));

            Assert.Equal(15_000L, ConsultationFee.Outstanding(true, 15_000, 0));

            // A PART PAYMENT DOES NOT OPEN THE DOOR. The cloud's comment is
            // explicit about it: somebody who has paid half of a consultation
            // has not paid for a consultation.
            Assert.Equal(5_000L, ConsultationFee.Outstanding(true, 15_000, 10_000));

            Assert.Equal(0L, ConsultationFee.Outstanding(true, 15_000, 15_000));

            // Overpaid — the rest of the bill — is not a negative shortfall.
            Assert.Equal(0L, ConsultationFee.Outstanding(true, 15_000, 40_000));
        });

        tests.Add("fee", "the refusal names the shortfall and the fee", async () =>
        {
            await Task.CompletedTask;

            var refused = Assert.Throws<ServiceException>(() =>
                ConsultationFee.AssertCleared(true, 15_000, 10_000));

            // THE AMOUNT IS THE POINT. "The fee has not been cleared" does not
            // tell a cashier how much to take, which is the one thing the person
            // reading this sentence is about to do.
            Assert.Contains(refused.Message, "5,000");
            Assert.Contains(refused.Message, "15,000");
            Assert.Contains(refused.Message, "cashier");
        });

        tests.Add("fee", "a gated visit is refused the doctor, and let in once it is paid", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "waiting_doctor");

            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                service.MoveAsync(
                    new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                    Caller.System));

            Assert.Equal("visit.fee.unpaid", refused.Code);
            Assert.Contains(refused.Message, "15,000");

            // THE VISIT DID NOT MOVE. A refusal that wrote the row first and
            // judged it after would be a doctor's queue that empties itself.
            Assert.Equal("waiting_doctor", await StatusOfAsync(fixture, visitId));

            // The cashier takes the money at the branch desk. On this node that
            // is a payment ROW and nothing else — the declarative writer
            // maintains no totals — which is exactly why the gate does not read
            // hms_bills.paid alone.
            await PayAsync(fixture, visitId, 15_000);

            var moved = await service.MoveAsync(
                new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                Caller.System);

            Assert.Equal("in_consultation", moved.Status);
        });

        tests.Add("fee", "a part payment still does not open the door", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "waiting_doctor");

            await PayAsync(fixture, visitId, 10_000);

            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                service.MoveAsync(
                    new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                    Caller.System));

            Assert.Contains(refused.Message, "5,000");
        });

        tests.Add("fee", "a voided payment is not money", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "waiting_doctor");

            await PayAsync(fixture, visitId, 15_000, voided: true);

            // VOIDING A PAYMENT UNWINDS IT, which is the cloud's rule for a
            // voided bill as well: there is no longer a settled fee behind it.
            await Assert.ThrowsAsync<ServiceException>(() =>
                service.MoveAsync(
                    new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                    Caller.System));
        });

        tests.Add("fee", "the cloud's own total clears the gate with no payment row here", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "waiting_doctor");

            // MONEY TAKEN BY A ROUTE THAT WRITES NO PAYMENT ROW HERE — a
            // write-off, an insurer's share, a payment the cloud recorded before
            // this node had pulled the payments table. The cloud's total is a
            // floor under what this branch can count, and ignoring it would
            // refuse a patient the cloud considers settled.
            await fixture.Database.ExecuteAsync(
                "UPDATE hms_bills SET paid = 15000 WHERE visit_id = :visit",
                new Dictionary<string, object?> { ["visit"] = visitId });

            var moved = await service.MoveAsync(
                new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                Caller.System);

            Assert.Equal("in_consultation", moved.Status);
        });

        tests.Add("fee", "only the doctor's door is gated, not triage", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "waiting_triage");

            // THE FEE BUYS THE DOCTOR'S TIME. An unpaid patient is still
            // triaged, still has their vitals taken, and still walks back to the
            // cashier; gating triage would turn them away at the door of the
            // building instead of the door of the room.
            var moved = await service.MoveAsync(
                new MoveVisitRequest { VisitId = visitId, To = "waiting_doctor" },
                Caller.System);

            Assert.Equal("waiting_doctor", moved.Status);
        });

        tests.Add("fee", "an ungated visit is not asked about money at all", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            // fee_required = 0 with a fee recorded: a consultation was chosen and
            // reception did not require it up front. This is the ordinary state
            // of every visit this node opens.
            var visitId = await SeedVisitAsync(fixture, "waiting_doctor", fee: 15_000, gated: false);

            var moved = await service.MoveAsync(
                new MoveVisitRequest { VisitId = visitId, To = "in_consultation" },
                Caller.System);

            Assert.Equal("in_consultation", moved.Status);
        });

        tests.Add("fee", "a visit opened here records the consultation and gates nothing", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var patients = new PatientRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);
            var service = Service(fixture, visits);

            var patient = await new PatientService(
                    patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, fixture.BranchCode)
                .RegisterAsync(new RegisterPatientRequest { FullName = "Aber Grace", AgeYears = 29 }, Caller.System);

            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(consultation, opened.ConsultationServiceId);

            // THE PRICE IS SNAPSHOTTED, not looked up later: raising the fee
            // tomorrow must not change what today's visit was opened at.
            Assert.Equal(12_000L, opened.ConsultationFee);

            // AND NO GATE. Nothing on this node can raise the bill that would
            // make it payable, so a gate set here is one nobody at this desk
            // could clear. The cloud sets gates; this node honours them.
            Assert.False(opened.FeeRequired, "A branch desk gated a visit it cannot charge for.");
        });

        /*
         * ───────────────────────────────────────────────────────────────────
         * THE FREE WINDOW
         * ───────────────────────────────────────────────────────────────────
         *
         * "Allow patients who have paid for medical consultation to return
         * within 14 days without paying another consultation fee."
         *
         * The branch cannot charge, so this is not about letting a patient
         * through — a branch-opened visit was never gated. It is about what the
         * branch RECORDS, and therefore what the cloud's reports read after the
         * sync: a visit opened here with a fee the cloud itself would have
         * waived is a consultation on no bill with nothing to explain it.
         */
        tests.Add("fee", "a patient who paid inside the window is not charged for the consultation again", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            var patient = await PatientAsync(fixture);
            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            // FOUR DAYS AGO, AND PAID IN FULL AT THE CASHIER.
            await PaidVisitAsync(fixture, patient.Id, fee: 12_000, daysAgo: 4, paid: 12_000);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(0L, opened.ConsultationFee);

            // AND THE CONSULTATION STAYS ON THE RECORD. What was given is part
            // of the visit even when it was given free — the reports read this
            // column to know which consultation it was.
            Assert.Equal(consultation, opened.ConsultationServiceId);

            // THE WAIVER IS ON THE AUDIT LINE, naming the visit that earned it,
            // which is where the cloud records it too.
            var line = await fixture.Database
                .ScalarAsync<string>(
                    "SELECT details FROM hms_audit_log WHERE action = 'visit.opened' ORDER BY rev DESC LIMIT 1")
                .ConfigureAwait(false);

            Assert.NotNull(line);
            Assert.Contains(line!, "consultation.grace_window");
            Assert.Contains(line!, "paid_days_ago");
        });

        /*
         * THE FEE IS CLEARED OR IT IS NOT. A patient who paid five of fifteen
         * thousand has not paid for a consultation, and the same code says so
         * here as at the doctor's door — ConsultationFee.Outstanding.
         */
        tests.Add("fee", "a part-paid consultation does not earn the free window", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            var patient = await PatientAsync(fixture);
            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            await PaidVisitAsync(fixture, patient.Id, fee: 15_000, daysAgo: 4, paid: 5_000);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(12_000L, opened.ConsultationFee);
        });

        /*
         * A WAIVER DOES NOT ROLL FORWARD. If a free consultation could itself
         * start a new window, one paid visit would buy a patient free
         * consultations for ever, a fortnight at a time. It cannot, and the
         * reason is mechanical rather than a flag: a waived visit carries a zero
         * fee, and only a visit whose fee was ABOVE zero is ever considered.
         */
        tests.Add("fee", "a consultation that was itself waived earns nothing", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            var patient = await PatientAsync(fixture);
            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            // A visit that named a consultation and was charged nothing for it.
            await PaidVisitAsync(fixture, patient.Id, fee: 0, daysAgo: 4, paid: 0);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(12_000L, opened.ConsultationFee);
        });

        tests.Add("fee", "a consultation older than the window is charged again", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            var patient = await PatientAsync(fixture);
            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            await PaidVisitAsync(fixture, patient.Id, fee: 12_000, daysAgo: 20, paid: 12_000);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(12_000L, opened.ConsultationFee);
        });

        /*
         * ZERO DAYS IS A POLICY AND NOT AN UNSET VALUE: a hospital that charges
         * for every consultation sets 0, and the window never opens. Read from
         * the settings row the cloud sent, like every other policy here.
         */
        tests.Add("fee", "a hospital that allows no free window charges the consultation again", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var service = Service(fixture, visits);

            var patient = await PatientAsync(fixture);
            var consultation = await SeedConsultationAsync(fixture, "General consultation", price: 12_000);

            await fixture.SeedAsync(
                "hms_settings", "s-grace", rev: 1, updatedAt: "2026-01-01 00:00:00",
                ("setting_key", "consultation.grace_days"), ("setting_value", "0"));

            await PaidVisitAsync(fixture, patient.Id, fee: 12_000, daysAgo: 4, paid: 12_000);

            var opened = await service.OpenAsync(
                new OpenVisitRequest
                {
                    PatientId = patient.Id,
                    Type = "opd",
                    ConsultationServiceId = consultation,
                },
                Caller.System);

            Assert.Equal(12_000L, opened.ConsultationFee);
        });

        tests.Add("fee", "a service that is not a consultation is refused by name", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var patients = new PatientRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);
            var service = Service(fixture, visits);

            var patient = await new PatientService(
                    patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, fixture.BranchCode)
                .RegisterAsync(new RegisterPatientRequest { FullName = "Opio Daniel", AgeYears = 52 }, Caller.System);

            // The admission fee is a service and is not a consultation. Taken
            // from the whole catalogue it would be snapshotted onto the visit as
            // the price of a consultation it was not — the cloud validates
            // against the consultations alone for this reason.
            var admission = await SeedConsultationAsync(fixture, "Admission fee", price: 50_000, type: "admission");

            var refused = await Assert.ThrowsAsync<ValidationException>(() =>
                service.OpenAsync(
                    new OpenVisitRequest
                    {
                        PatientId = patient.Id,
                        Type = "ipd",
                        ConsultationServiceId = admission,
                    },
                    Caller.System));

            Assert.Contains(string.Join(" ", refused.Errors.Keys), "consultation_service_id");
        });

        tests.Add("fee", "a withdrawn consultation is refused as well", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var visits = new VisitRepository(fixture.Database);
            var patients = new PatientRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);
            var service = Service(fixture, visits);

            var patient = await new PatientService(
                    patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, fixture.BranchCode)
                .RegisterAsync(new RegisterPatientRequest { FullName = "Nakato Joy", AgeYears = 23 }, Caller.System);

            var withdrawn = await SeedConsultationAsync(fixture, "Old rate", price: 5_000, active: false);

            await Assert.ThrowsAsync<ValidationException>(() =>
                service.OpenAsync(
                    new OpenVisitRequest
                    {
                        PatientId = patient.Id,
                        Type = "opd",
                        ConsultationServiceId = withdrawn,
                    },
                    Caller.System));
        });

        tests.Add("fee", "writing the consultation is gated too, not only the queue move", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // THE SECOND DOOR, AND THE REASON THE CLOUD PUTS THIS RULE IN THE
            // ENTITY. There are two ways into a consultation — moving the visit
            // into the queue and saving the note — and a rule that lives in one
            // of them holds for one of them. On this node they are two unrelated
            // code paths: a hand-written route and the declarative writer, in
            // two projects that do not reference each other.
            var screens = await ScreensAsync(fixture);
            var visitId = await GatedVisitAsync(fixture, fee: 15_000, status: "in_consultation");

            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                screens.WriteAsync(
                    new WriteRequest
                    {
                        Action = "visit.consultation",
                        Id = visitId,
                        Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["diagnosis"] = "Malaria",
                            ["notes"] = "Written without paying.",
                        },
                    },
                    Doctor));

            Assert.Equal("visit.fee.unpaid", refused.Code);

            // NOTHING WAS WRITTEN. The refusal comes before the writer, so there
            // is no consultation row to find afterwards.
            Assert.Equal(0, await fixture.CountAsync("hms_consultations"));

            await PayAsync(fixture, visitId, 15_000);

            var written = await screens.WriteAsync(
                new WriteRequest
                {
                    Action = "visit.consultation",
                    Id = visitId,
                    Values = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["diagnosis"] = "Malaria",
                        ["notes"] = "Written after the cashier took the fee.",
                    },
                },
                Doctor);

            Assert.True(written.Id.Length > 0, "The consultation did not write once the fee was cleared.");
            Assert.Equal(1, await fixture.CountAsync("hms_consultations"));
        });

        tests.Add("fee", "the declarative path cannot gate a visit, whatever the form sends", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var schema = await SchemaCatalogue.ReadAsync(fixture.Database);
            var planner = new ActionPlanner(DeclarationLoader.Current, schema);

            Assert.True(planner.Supports("visit.open", out var why), why ?? "");

            var fill = planner.Plans["visit.open"].Fill;

            // THE TICK ARRIVES AS A LITERAL ZERO AND NOT AS WHAT WAS SENT. The
            // cloud's form defaults this ON, so without the override every visit
            // opened through the declarative path from a branch desk would be
            // gated the moment the console manifest catches up with the cloud —
            // and no cashier here could clear it.
            Assert.True(
                fill.ContainsKey("fee_required"),
                "visit.open does not pin fee_required, so a branch could gate a visit it cannot charge for.");

            Assert.Equal("0", fill["fee_required"].Text ?? "");
        });
    }

    /// <summary>A doctor, who is who meets this gate.</summary>
    private static readonly Caller Doctor = new()
    {
        UserId = "44444444-4444-4444-8444-444444444444",
        Username = "test-doctor",
        Roles = [Role.Doctor],
    };

    private static async Task<ScreenService> ScreensAsync(Fixture fixture)
    {
        var schema = await SchemaCatalogue.ReadAsync(fixture.Database);
        var planner = new ActionPlanner(DeclarationLoader.Current, schema);

        return new ScreenService(
            fixture.Database,
            fixture.Permits,
            planner,
            new ScreenWriter(
                fixture.Database,
                fixture.Work,
                fixture.Audit,
                planner,
                new NumberSequence(fixture.Database, fixture.Clock),
                fixture.BranchId,
                fixture.BranchCode),
            schema,
            fixture.BranchId);
    }

    /// <summary>A registered patient, through the real registration path.</summary>
    private static Task<PatientDto> PatientAsync(Fixture fixture) =>
        new PatientService(
                new PatientRepository(fixture.Database),
                new NumberSequence(fixture.Database, fixture.Clock),
                fixture.Work,
                fixture.Audit,
                fixture.Permits,
                fixture.BranchCode)
            .RegisterAsync(new RegisterPatientRequest { FullName = "Aber Grace", AgeYears = 29 }, Caller.System);

    /// <summary>
    /// A consultation this patient had N days ago, and what was paid for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// DATED FROM THE FIXTURE'S CLOCK, NOT FROM A LITERAL. The window is
    /// measured against `now`, and the other fixtures in this file use a fixed
    /// 2026-12-16 that is eleven months AFTER the frozen clock — a visit seeded
    /// at that date is in the future and no window reasoning about it means
    /// anything.
    /// </para>
    /// <para>
    /// GATED AND BILLED, which is what a cloud-opened consultation looks like
    /// when it reaches a branch. A fee of zero is the waived case and gets no
    /// bill at all, because a waived consultation was never charged.
    /// </para>
    /// </remarks>
    private static async Task<string> PaidVisitAsync(
        Fixture fixture,
        string patientId,
        long fee,
        int daysAgo,
        long paid)
    {
        var at = LocalStore.Stamp(fixture.Clock.UtcNow.AddDays(-daysAgo));
        var visitId = "visit-" + Guid.NewGuid().ToString("N")[..8];

        await fixture.SeedAsync(
            "hms_visits", visitId, rev: 1, updatedAt: at,
            ("visit_no", "V-" + visitId[..4]),
            ("patient_id", patientId),
            ("type", "opd"),
            ("status", "closed"),
            ("consultation_service_id", "svc-earlier"),
            ("consultation_fee", fee),
            ("fee_required", fee > 0 ? 1 : 0),
            ("created_at", at));

        if (fee <= 0)
        {
            return visitId;
        }

        await fixture.SeedAsync(
            "hms_bills", "bill-for-" + visitId, rev: 1, updatedAt: at,
            ("bill_no", "B-" + visitId[..4]),
            ("visit_id", visitId),
            ("patient_id", patientId),
            ("patient_name", "Aber Grace"),
            ("total", fee),
            ("paid", paid),
            ("balance", fee - paid),
            ("status", "open"),
            ("is_counter_sale", 0));

        return visitId;
    }

    private static VisitService Service(Fixture fixture, VisitRepository visits) =>
        new(
            visits,
            new PatientRepository(fixture.Database),
            new VitalsRepository(fixture.Database),
            new NumberSequence(fixture.Database, fixture.Clock),
            fixture.Work,
            fixture.Audit,
            fixture.Permits,
            fixture.BranchCode);

    /// <summary>A visit gated by the cloud, with the bill the cloud sent behind it.</summary>
    private static async Task<string> GatedVisitAsync(Fixture fixture, long fee, string status)
    {
        var visitId = await SeedVisitAsync(fixture, status, fee, gated: true);

        // THE BILL COMES DOWN WITH THE VISIT. A gated visit always has one,
        // because the cloud raised the charge in the same act as the gate — and
        // it is what the branch cashier takes the money against.
        await fixture.SeedAsync(
            "hms_bills",
            "bill-for-" + visitId,
            rev: 1,
            updatedAt: "2026-12-16 08:00:00",
            ("bill_no", "B-1"),
            ("visit_id", visitId),
            ("patient_id", "p-fee"),
            ("patient_name", "Fee Patient"),
            ("total", fee),
            ("paid", 0L),
            ("balance", fee),
            ("status", "open"),
            ("is_counter_sale", 0));

        return visitId;
    }

    private static async Task<string> SeedVisitAsync(Fixture fixture, string status, long fee, bool gated)
    {
        var visitId = "visit-" + Guid.NewGuid().ToString("N")[..8];

        await fixture.SeedAsync(
            "hms_visits",
            visitId,
            rev: 1,
            updatedAt: "2026-12-16 08:00:00",
            ("visit_no", "V-" + visitId[..4]),
            ("patient_id", "p-fee"),
            ("type", "opd"),
            ("status", status),
            ("consultation_fee", fee),
            ("fee_required", gated ? 1 : 0));

        return visitId;
    }

    private static async Task<string> SeedConsultationAsync(
        Fixture fixture,
        string name,
        long price,
        string type = "consultation",
        bool active = true)
    {
        var id = "svc-" + Guid.NewGuid().ToString("N")[..8];

        await fixture.SeedAsync(
            "hms_services",
            id,
            rev: 1,
            updatedAt: "2026-12-16 08:00:00",
            ("name", name),
            ("service_type", type),
            ("price", price),
            ("is_active", active ? 1 : 0));

        return id;
    }

    /// <summary>What taking a payment at a branch desk actually writes.</summary>
    private static Task PayAsync(Fixture fixture, string visitId, long amount, bool voided = false) =>
        fixture.SeedAsync(
            "hms_payments",
            "pay-" + Guid.NewGuid().ToString("N")[..8],
            rev: 1,
            updatedAt: "2026-12-16 09:00:00",
            ("receipt_no", "R-1"),
            ("bill_id", "bill-for-" + visitId),
            ("amount", amount),
            ("method", "cash"),
            ("paid_at", "2026-12-16 09:00:00"),
            ("is_voided", voided ? 1 : 0));

    private static Task<string?> StatusOfAsync(Fixture fixture, string visitId) =>
        fixture.ValueOfAsync("hms_visits", visitId, "status");
}
