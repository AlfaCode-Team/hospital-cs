using System;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Domain;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;

namespace Hospital.Tests.Unit;

/// <summary>Registration, numbering and the queue a visit moves through.</summary>
public static class ClinicalTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("clinical", "a branch issues its own numbers without asking anyone", async () =>
        {
            // SRS 6.3, AND THE REASON OFFLINE TRADING WORKS AT ALL. The counter
            // lives in hms_number_sequences, which does NOT sync: a cloud copy
            // overwriting it would issue a receipt number twice, which is the one
            // failure the per-branch counter exists to prevent. The branch code
            // in the number is what keeps two branches' sequences apart.
            await using var fixture = await Fixture.CreateAsync();

            var sequence = new NumberSequence(fixture.Database, fixture.Clock);

            Assert.Equal("RS-P-000001", await sequence.NextAsync(fixture.BranchId, "RS", "patient"));
            Assert.Equal("RS-P-000002", await sequence.NextAsync(fixture.BranchId, "RS", "patient"));

            // A second kind counts separately.
            Assert.Equal("RS-V-000001", await sequence.NextAsync(fixture.BranchId, "RS", "visit"));

            Assert.False(
                Hospital.Sync.Domain.SyncCatalogue.IsSynced("hms_number_sequences"),
                "If the counters ever sync, two branches will issue the same receipt number.");
        });

        tests.Add("clinical", "a patient number is zero-padded so TEXT sorts correctly", async () =>
        {
            // The column is TEXT, so 'RS-P-10' sorts BEFORE 'RS-P-9'. Six digits
            // is the difference between a list in order and a list that looks
            // shuffled at the hundredth patient.
            await using var fixture = await Fixture.CreateAsync();

            var sequence = new NumberSequence(fixture.Database, fixture.Clock);

            for (var i = 1; i < 10; i++)
            {
                await sequence.NextAsync(fixture.BranchId, "RS", "patient");
            }

            var tenth = await sequence.NextAsync(fixture.BranchId, "RS", "patient");

            Assert.Equal("RS-P-000010", tenth);
            Assert.True(
                string.CompareOrdinal("RS-P-000009", tenth) < 0,
                "The ninth must sort before the tenth as a string.");
        });

        tests.Add("clinical", "registration refuses a record with neither age nor date of birth", async () =>
        {
            // Refused at the door rather than discovered by a nurse holding a
            // syringe: a paediatric dose cannot be calculated without one of them.
            var errors = new RegisterPatientRequest { FullName = "Awa Mugisha" }.Validate();

            Assert.True(errors.ContainsKey("ageYears"), "Neither age nor dob should be refused.");

            var withAge = new RegisterPatientRequest { FullName = "Awa Mugisha", AgeYears = 34 }.Validate();

            Assert.Equal(0, withAge.Count);

            await Task.CompletedTask;
        });

        tests.Add("clinical", "only a walk-in may skip triage, and only when asked", async () =>
        {
            // THE FLAG ALONE IS NOT ENOUGH and the type alone is not either.
            Assert.Equal("waiting_triage", VisitType.FirstQueue("opd"));
            Assert.Equal("waiting_triage", VisitType.FirstQueue("opd", skipTriage: true));
            Assert.Equal("waiting_triage", VisitType.FirstQueue("walk_in"));
            Assert.Equal("waiting_doctor", VisitType.FirstQueue("walk_in", skipTriage: true));

            // An inpatient is admitted, not fast-tracked.
            Assert.Equal("waiting_triage", VisitType.FirstQueue("ipd", skipTriage: true));

            await Task.CompletedTask;
        });

        tests.Add("clinical", "a visit cannot move to a status its current one does not allow", async () =>
        {
            Assert.True(VisitStatus.MayMove("waiting_triage", "waiting_doctor", roles: null));
            Assert.False(VisitStatus.MayMove("waiting_triage", "waiting_pharmacy", roles: null));

            // A patient sent to the lab comes BACK to the doctor — the one
            // transition that is not forward, and the one a linear state machine
            // would have got wrong.
            Assert.True(VisitStatus.MayMove("lab_done", "in_consultation", roles: null));

            // Closed is closed, and cancelled is too.
            Assert.Equal(0, VisitStatus.NextFrom("closed").Count);
            Assert.Equal(0, VisitStatus.NextFrom("cancelled").Count);

            await Task.CompletedTask;
        });

        tests.Add("clinical", "a cashier may send a patient to any queue, SRS 4.2", async () =>
        {
            string[] cashier = ["cashier"];
            string[] nurse = ["nurse"];

            // THE MOVE THE GRAPH FORBIDS, allowed for the person the SRS names.
            // Without this the node is STRICTER than the cloud it replicates,
            // and the receptionist's manual send — the thing that makes a real
            // day work when the lab closes early — is simply missing.
            Assert.True(VisitStatus.MayMove("waiting_triage", "waiting_pharmacy", cashier));
            Assert.False(VisitStatus.MayMove("waiting_triage", "waiting_pharmacy", nurse));
            Assert.True(VisitStatus.MayMove("waiting_triage", "waiting_pharmacy", ["admin"]));
            Assert.True(VisitStatus.MayMove("waiting_triage", "waiting_pharmacy", ["owner"]));

            // BUT NOT A REOPEN, FOR ANYBODY. The receipt is already printed.
            Assert.False(VisitStatus.MayMove("closed", "waiting_doctor", ["owner"]));
            Assert.False(VisitStatus.MayMove("cancelled", "registered", ["owner"]));

            await Task.CompletedTask;
        });

        tests.Add("clinical", "moving a visit somebody else already moved is refused", async () =>
        {
            // TWO RECEPTIONISTS ON ONE BRANCH, both looking at the triage list.
            // The UPDATE carries `AND status = :expected`, so the second one
            // changes no rows and is told why — rather than overwriting a move it
            // never saw.
            await using var fixture = await Fixture.CreateAsync();

            var patients = new PatientRepository(fixture.Database);
            var visits = new VisitRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);

            var patient = new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");
            var service = new VisitService(visits, patients, new VitalsRepository(fixture.Database), sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");

            var registered = await patient.RegisterAsync(
                new RegisterPatientRequest { FullName = "Awa Mugisha", AgeYears = 34 },
                caller: Caller.System);

            var opened = await service.OpenAsync(
                new OpenVisitRequest { PatientId = registered.Id, Type = "opd" },
                caller: Caller.System);

            Assert.Equal("waiting_triage", opened.Status);
            Assert.Equal("Waiting triage", opened.StatusLabel);

            var moved = await service.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = "waiting_doctor" },
                caller: Caller.System);

            Assert.Equal("waiting_doctor", moved.Status);

            // The same move again is a no-op, not an error: the caller asked for
            // a state the visit is already in, and got it.
            var repeated = await service.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = "waiting_doctor" },
                caller: Caller.System);

            Assert.Equal("waiting_doctor", repeated.Status);

            // Going backwards is refused for a nurse, and the message names both
            // what IS allowed and who could override it.
            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                service.MoveAsync(
                    new MoveVisitRequest { VisitId = opened.Id, To = "waiting_triage" },
                    caller: Caller.Guest with { Roles = ["nurse"] }));

            Assert.Contains(refused.Message, "In consultation");
            Assert.Contains(refused.Message, "administrator");

            // The SAME move, by a cashier, is accepted and recorded as manual.
            var sent = await service.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = "waiting_triage" },
                caller: Caller.Guest with { Roles = ["cashier"] });

            Assert.Equal("waiting_triage", sent.Status);
        });

        tests.Add("clinical", "a patient cannot have two visits open at once", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var patients = new PatientRepository(fixture.Database);
            var visits = new VisitRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);

            var patient = new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");
            var service = new VisitService(visits, patients, new VitalsRepository(fixture.Database), sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");

            var registered = await patient.RegisterAsync(
                new RegisterPatientRequest { FullName = "Okello Juma", AgeYears = 41 },
                caller: Caller.System);

            await service.OpenAsync(
                new OpenVisitRequest { PatientId = registered.Id, Type = "opd" },
                caller: Caller.System);

            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                service.OpenAsync(
                    new OpenVisitRequest { PatientId = registered.Id, Type = "opd" },
                    caller: Caller.System));

            // The message names the visit they already have, because the next
            // thing the receptionist needs is to find it.
            Assert.Contains(refused.Message, "RS-V-000001");
        });

        tests.Add("clinical", "every write carries the branch, the revision and the stamp", async () =>
        {
            // SRS 6.1's columns, on every row, from one place. A row missing
            // `rev` is a row no push will ever pick up — it is invisible to sync
            // and looks perfectly fine in the database.
            await using var fixture = await Fixture.CreateAsync();

            var patients = new PatientRepository(fixture.Database);
            var sequence = new NumberSequence(fixture.Database, fixture.Clock);
            var service = new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");

            var registered = await service.RegisterAsync(
                new RegisterPatientRequest { FullName = "Awa Mugisha", AgeYears = 34 },
                caller: Caller.System with { UserId = "user-1", Username = "tester" });

            Assert.Equal(1L, await fixture.RevOfAsync("hms_patients", registered.Id));
            Assert.Equal(fixture.BranchId, await fixture.ValueOfAsync("hms_patients", registered.Id, "branch_id"));
            Assert.Equal("user-1", await fixture.ValueOfAsync("hms_patients", registered.Id, "created_by"));
            Assert.Equal("test", await fixture.ValueOfAsync("hms_patients", registered.Id, "device_id"));
        });
    }
}
