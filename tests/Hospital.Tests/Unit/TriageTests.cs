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

public static class TriageTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("triage", "BMI is kilograms over metres squared, and null without both", async () =>
        {
            // THE CENTIMETRES. 70 kg at 170 cm is 24.2, not 0.0024 — which is
            // what dividing by 170² gives, and what a chart would then show
            // without anything looking broken.
            //
            // EVERY NUMBER HERE WAS COMPUTED BY THE CLOUD'S OWN PHP and copied
            // from its output, not worked out by hand: round(62.5/1.65², 1) is
            // 23.0 and round(62.5/1.652², 1) is 22.9, and getting that pair the
            // wrong way round is exactly the slip this test is here to catch.
            Assert.Equal(24.2, VitalSigns.Bmi(70, 170));
            Assert.Equal(23.0, VitalSigns.Bmi(62.5, 165));
            Assert.Equal(22.9, VitalSigns.Bmi(62.5, 165.2));

            // A CHILD, where the wrong unit is least likely to be noticed.
            Assert.Equal(15.6, VitalSigns.Bmi(12.5, 89.5));

            Assert.Null(VitalSigns.Bmi(70, null));
            Assert.Null(VitalSigns.Bmi(null, 170));

            // ZERO IS NOT A HEIGHT. Without this it divides by zero and C#
            // returns Infinity rather than throwing — which stores, syncs, and
            // renders as "∞".
            Assert.Null(VitalSigns.Bmi(70, 0));
            Assert.Null(VitalSigns.Bmi(0, 170));

            await Task.CompletedTask;
        });

        tests.Add("triage", "a reading outside its window is flagged, never refused", async () =>
        {
            var measurements = new System.Collections.Generic.Dictionary<string, double?>
            {
                ["temperature"] = 41.2,
                ["spo2"] = 88,
                ["pulse"] = 72,
                ["blood_sugar"] = null,
            };

            var flags = VitalSigns.Abnormal(measurements);

            Assert.Equal(2, flags.Count, "a fever and a low saturation, and nothing else");

            foreach (var flag in flags)
            {
                if (flag.Field == "temperature")
                {
                    Assert.Equal("high", flag.Direction);
                    Assert.Equal(37.5, flag.High);
                }

                if (flag.Field == "spo2")
                {
                    Assert.Equal("low", flag.Direction);
                }
            }

            // A MEASUREMENT NOBODY TOOK IS NOT "LOW". A null read as zero would
            // put every untaken reading in red, which trains people to ignore red.
            foreach (var flag in flags)
            {
                Assert.True(flag.Field != "blood_sugar", "a null blood sugar was flagged as abnormal");
            }

            // And the alarming value is still a valid request: the form accepts
            // it, because a temperature of 41 is the reading triage exists for.
            var request = new RecordVitalsRequest { VisitId = "v", Temperature = 41.2, Spo2 = 88 };

            Assert.Equal(0, request.Validate().Count, "an alarming but possible reading was refused");

            await Task.CompletedTask;
        });

        tests.Add("triage", "an implausible reading IS refused, and says what was expected", async () =>
        {
            var request = new RecordVitalsRequest
            {
                VisitId = "v",
                Height = 3.65,       // metres typed into a centimetres box
                Pulse = 1200,
                Temperature = 365,   // a decimal point missed
            };

            var errors = request.Validate();

            Assert.True(errors.ContainsKey("height"), "3.65 cm passed as a height");
            Assert.True(errors.ContainsKey("pulse"));
            Assert.True(errors.ContainsKey("temperature"));
            Assert.Contains(errors["height"], "260");

            await Task.CompletedTask;
        });

        tests.Add("triage", "a blood pressure is two numbers, in the right order", async () =>
        {
            Assert.True(
                new RecordVitalsRequest { VisitId = "v", BpSystolic = 120 }.Validate().ContainsKey("bpSystolic"),
                "a systolic alone was accepted");

            Assert.True(
                new RecordVitalsRequest { VisitId = "v", BpDiastolic = 80 }.Validate().ContainsKey("bpSystolic"),
                "a diastolic alone was accepted");

            // SWAPPED, which is how a blood pressure is actually mistyped.
            var swapped = new RecordVitalsRequest { VisitId = "v", BpSystolic = 80, BpDiastolic = 120 }.Validate();

            Assert.True(swapped.ContainsKey("bpDiastolic"));
            Assert.Contains(swapped["bpDiastolic"], "swapped");

            Assert.Equal(
                0,
                new RecordVitalsRequest { VisitId = "v", BpSystolic = 120, BpDiastolic = 80 }.Validate().Count);

            await Task.CompletedTask;
        });

        tests.Add("triage", "the extended triage fields take only the cloud's values", async () =>
        {
            var bad = new RecordVitalsRequest
            {
                VisitId = "v",
                Muac = 11.5,
                Oedema = "yes",                     // the vocabulary is none|mild|moderate|severe
                NutritionStatus = "malnourished",   // not one of the four
                TriageCategory = "urgent",          // not one of the three
            }.Validate();

            Assert.True(bad.ContainsKey("oedema"));
            Assert.True(bad.ContainsKey("nutritionStatus"));
            Assert.True(bad.ContainsKey("triageCategory"));
            Assert.Contains(bad["nutritionStatus"], "severe_acute");

            var good = new RecordVitalsRequest
            {
                VisitId = "v",
                Muac = 11.5,
                Oedema = "moderate",
                NutritionStatus = "severe_acute",
                TriageCategory = "emergency",
            }.Validate();

            Assert.Equal(0, good.Count);

            await Task.CompletedTask;
        });

        tests.Add("triage", "recording vitals sends the patient on, FROM TRIAGE ONLY", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var (triage, visits, opened) = await OpenAsync(fixture, skipTriage: false);

            Assert.Equal(VisitStatus.WaitingTriage, opened.Status);

            var first = await triage.RecordAsync(
                new RecordVitalsRequest
                {
                    VisitId = opened.Id,
                    Weight = 62.5,
                    Height = 165,
                    Temperature = 38.9,
                    BpSystolic = 128,
                    BpDiastolic = 84,
                    TriageCategory = "priority",
                },
                caller: Caller.System);

            Assert.True(first.MovedOn, "a visit in triage was not sent on");
            Assert.Equal(VisitStatus.WaitingDoctor, first.Visit.Status);

            // THE BMI CAME FROM THE SERVER, computed and stored — not echoed.
            Assert.Equal(23.0, first.Vitals.Bmi);
            Assert.Equal(1, first.Vitals.Abnormal.Count, "the fever should be the one flag");
            Assert.Equal("temperature", first.Vitals.Abnormal[0].Field);

            // ── The rule that matters. Send the patient to the lab, take
            //    vitals AGAIN, and the visit must STAY in the lab. Without the
            //    guard this drags the patient back to the doctor's queue
            //    because a nurse recorded a temperature.
            await visits.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = VisitStatus.InConsultation },
                caller: Caller.System);

            await visits.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = VisitStatus.WaitingLab },
                caller: Caller.System);

            var second = await triage.RecordAsync(
                new RecordVitalsRequest { VisitId = opened.Id, Temperature = 37.1 },
                caller: Caller.System);

            Assert.False(second.MovedOn, "vitals taken outside triage moved the visit");
            Assert.Equal(VisitStatus.WaitingLab, second.Visit.Status);

            // Both sets are kept. Vitals are a history, not a field on a visit.
            var history = await triage.HistoryAsync(opened.Id, Caller.System);

            Assert.Equal(2, history.Count);
            Assert.Equal(37.1, history[0].Temperature, "newest first");
            Assert.Equal(38.9, history[1].Temperature);

            await Task.CompletedTask;
        });

        tests.Add("triage", "an empty form is refused in words a nurse can act on", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var (triage, _, opened) = await OpenAsync(fixture, skipTriage: false);

            var refused = await Assert.ThrowsAsync<ValidationException>(() =>
                triage.RecordAsync(new RecordVitalsRequest { VisitId = opened.Id }, caller: Caller.System));

            Assert.Contains(refused.Errors["weight"], "at least one measurement");

            // AND NOTHING WAS WRITTEN. A refusal that still inserts a row of
            // nulls leaves a visit looking triaged.
            Assert.Equal(0, (await triage.HistoryAsync(opened.Id, Caller.System)).Count);
            Assert.Equal(0, await fixture.CountAsync("hms_vitals"));

            await Task.CompletedTask;
        });

        tests.Add("triage", "a closed visit takes no more vitals", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var (triage, visits, opened) = await OpenAsync(fixture, skipTriage: true);

            await visits.MoveAsync(
                new MoveVisitRequest { VisitId = opened.Id, To = VisitStatus.Closed },
                caller: Caller.Guest with { Roles = ["cashier"] });

            var refused = await Assert.ThrowsAsync<ServiceException>(() =>
                triage.RecordAsync(
                    new RecordVitalsRequest { VisitId = opened.Id, Temperature = 37.0 },
                    caller: Caller.System));

            Assert.Contains(refused.Message, "closed");
            Assert.Equal(0, await fixture.CountAsync("hms_vitals"));

            await Task.CompletedTask;
        });

        tests.Add("triage", "the vitals row carries the sync stamp the cloud needs", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            var (triage, _, opened) = await OpenAsync(fixture, skipTriage: false);

            var result = await triage.RecordAsync(
                new RecordVitalsRequest { VisitId = opened.Id, Weight = 70, Height = 170, HasFever = true },
                caller: Caller.System with { UserId = "user-1", Username = "tester" });

            var id = result.Vitals.Id;

            // WITHOUT A REVISION IT NEVER SYNCS. The row would sit on this node
            // looking perfectly recorded and reach the cloud never — which is
            // the failure this whole node exists to avoid.
            Assert.True(await fixture.RevOfAsync("hms_vitals", id) > 0, "hms_vitals row has no revision");
            Assert.Equal(fixture.BranchId, await fixture.ValueOfAsync("hms_vitals", id, "branch_id"));
            Assert.Equal("user-1", await fixture.ValueOfAsync("hms_vitals", id, "recorded_by"));

            // A BOOLEAN IS STORED AS 0/1, because the cloud reads it as a number
            // and SQLite would happily keep the string "True".
            Assert.Equal("1", await fixture.ValueOfAsync("hms_vitals", id, "has_fever"));

            // recorded_at is the unit of work's stamp, so it matches created_at
            // rather than being a second, later reading of the clock.
            Assert.Equal(
                await fixture.ValueOfAsync("hms_vitals", id, "created_at"),
                await fixture.ValueOfAsync("hms_vitals", id, "recorded_at"));

            await Task.CompletedTask;
        });
    }

    /// <summary>A registered patient with a visit open, and the two services.</summary>
    private static async Task<(TriageService Triage, VisitService Visits, VisitDto Opened)> OpenAsync(
        Fixture fixture,
        bool skipTriage)
    {
        var patients = new PatientRepository(fixture.Database);
        var visitRows = new VisitRepository(fixture.Database);
        var vitalRows = new VitalsRepository(fixture.Database);
        var sequence = new NumberSequence(fixture.Database, fixture.Clock);

        var patientService = new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");
        var visits = new VisitService(visitRows, patients, vitalRows, sequence, fixture.Work, fixture.Audit, fixture.Permits, "RS");
        var triage = new TriageService(vitalRows, visitRows, fixture.Work, fixture.Audit, fixture.Permits);

        var patient = await patientService.RegisterAsync(
            new RegisterPatientRequest { FullName = "Aisha Namatovu", AgeYears = 31 },
            caller: Caller.System);

        var opened = await visits.OpenAsync(
            new OpenVisitRequest
            {
                PatientId = patient.Id,
                Type = skipTriage ? VisitType.WalkIn : VisitType.Outpatient,
                SkipTriage = skipTriage,
            },
            caller: Caller.System);

        return (triage, visits, opened);
    }
}
