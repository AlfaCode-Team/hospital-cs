using System;
using System.Threading.Tasks;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Application;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Data.Settings;

namespace Hospital.Tests.Unit;

/// <summary>
/// PRN-4: "Every print is logged" and "reprints are labelled DUPLICATE".
/// </summary>
/// <remarks>
/// THE DUPLICATE FLAG IS THE WHOLE TEST. A second original receipt — or card,
/// or slip — is the document somebody uses twice, and the only thing standing
/// between a reprint and an original is that this count is taken on the SERVER,
/// inside the transaction that writes the log row. A client-side flag would be
/// reset by a page reload, which is what somebody does when a print fails.
/// </remarks>
public static class PrintTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("printing", "the first card is an original and the second is a duplicate", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, _) = Services(fixture);
            var patient = await patients
                .RegisterAsync(
                    new RegisterPatientRequest { FullName = "Card Holder", Sex = "female", AgeYears = 30 },
                    Clerk,
                    default)
                .ConfigureAwait(false);

            var first = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.False(first.IsDuplicate, "The very first print was labelled a duplicate.");
            Assert.Equal(1, first.Copy);
            Assert.Equal("patient_card", first.Document);
            Assert.Equal(patient.Id, first.DocumentId);

            // THE PATIENT IS ON THE PAPER, not in a field for the browser to
            // lay out. The node renders the document now, so the assertion that
            // means anything is what the printed lines say.
            Assert.True(
                Paper(first).Contains("Card Holder", StringComparison.Ordinal),
                "The patient's name is not on the card.");

            Assert.True(
                Paper(first).Contains(patient.PatientNo, StringComparison.Ordinal),
                "The patient number — the whole point of the card — is not on it.");

            // THE BRANCH AND THE TIME COME FROM THE SERVER, so a workstation
            // with a wrong clock cannot date a patient's card.
            Assert.Equal("TST", first.BranchCode);
            Assert.True(first.PrintedAt.Length > 0);

            var second = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.True(second.IsDuplicate, "A reprint was issued as an original.");
            Assert.Equal(2, second.Copy);

            var third = await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.Equal(3, third.Copy);
            Assert.True(third.IsDuplicate);
        });

        tests.Add("printing", "every print leaves a row, with its author and its flag", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, _) = Services(fixture);
            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Logged", AgeYears = 1 }, Clerk, default)
                .ConfigureAwait(false);

            await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);
            await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.Equal(2, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));

            var flags = await fixture.Database
                .ScalarAsync<long>("SELECT SUM(is_duplicate) FROM hms_print_log")
                .ConfigureAwait(false);

            Assert.Equal(1L, flags, "Exactly one of two prints should be flagged a duplicate.");

            var author = await fixture.Database
                .ScalarAsync<string>("SELECT printed_by FROM hms_print_log LIMIT 1")
                .ConfigureAwait(false);

            Assert.Equal("clerk-1", author);

            // THE ROW MUST CARRY A REVISION, or it never reaches the cloud.
            // hms_print_log is in the sync catalogue, so a rev of 0 would mean
            // the branch's print history stays on the branch.
            var rev = await fixture.Database
                .ScalarAsync<long>("SELECT MIN(rev) FROM hms_print_log")
                .ConfigureAwait(false);

            Assert.True(rev > 0, "A print row was written with no revision, so it will never sync.");
        });

        tests.Add("printing", "only the reprint is audited", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, _) = Services(fixture);
            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Audited", AgeYears = 2 }, Clerk, default)
                .ConfigureAwait(false);

            var registered = await fixture.CountAsync("hms_audit_log").ConfigureAwait(false);

            await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.Equal(
                registered,
                await fixture.CountAsync("hms_audit_log").ConfigureAwait(false),
                "A first print wrote an audit line, duplicating hms_print_log.");

            await print.CardAsync(patient.Id, Clerk).ConfigureAwait(false);

            Assert.Equal(
                registered + 1,
                await fixture.CountAsync("hms_audit_log").ConfigureAwait(false),
                "A reprint left no audit line — which is the one event anybody looks for.");

            var action = await fixture.Database
                .ScalarAsync<string>("SELECT action FROM hms_audit_log ORDER BY rev DESC LIMIT 1")
                .ConfigureAwait(false);

            Assert.Equal("patient_card.reprinted", action);
        });

        tests.Add("printing", "a slip carries the visit and a wait computed now", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, visits) = Services(fixture);
            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Waiting", AgeYears = 40 }, Clerk, default)
                .ConfigureAwait(false);

            var visit = await visits
                .OpenAsync(new OpenVisitRequest { PatientId = patient.Id, Type = "opd" }, Clerk)
                .ConfigureAwait(false);

            var slip = await print.SlipAsync(visit.Id, Clerk).ConfigureAwait(false);

            Assert.Equal("visit_slip", slip.Document);
            Assert.False(slip.IsDuplicate);

            var paper = Paper(slip);

            Assert.True(
                paper.Contains(visit.VisitNo, StringComparison.Ordinal),
                "The visit number is not on the slip.");

            Assert.True(
                paper.Contains("Waiting", StringComparison.Ordinal),
                "The patient's name is not on the slip.");

            // THE QUEUE IS ON THE SLIP, because that is what the patient is
            // holding it to find: which door to stand at. Printed upper case and
            // in the largest type the paper has — see DocumentBuilder.Slip.
            Assert.True(
                paper.Contains(visit.StatusLabel.ToUpperInvariant(), StringComparison.Ordinal),
                "Where the patient is going is not on the slip.");
        });

        tests.Add("printing", "a document that is not here is a 404, not an empty page", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, _, _) = Services(fixture);
            var refused = false;

            try
            {
                await print.CardAsync("11111111-1111-1111-1111-111111111111", Clerk).ConfigureAwait(false);
            }
            catch (AlfacodeTeam.ServicePlatform.Exceptions.ServiceException exception)
            {
                refused = true;

                Assert.Equal("patient.not_found", exception.Code);
                Assert.Equal(
                    AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.NotFound,
                    exception.Status);
            }

            Assert.True(refused, "Printing a patient who is not here did not fail.");

            // AND NOTHING WAS LOGGED. A print row for a document that was never
            // produced would make the next real print a duplicate.
            Assert.Equal(0, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));
        });

        tests.Add("printing", "a role that may not see a record may not print it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var (print, patients, _) = Services(fixture);
            var patient = await patients
                .RegisterAsync(new RegisterPatientRequest { FullName = "Private", AgeYears = 50 }, Clerk, default)
                .ConfigureAwait(false);

            // A GUEST HOLDS NO ROLE AT ALL, so the matrix denies 'patients'
            // outright — printing is gated at View, the same level as the screen
            // the clerk is already looking at.
            var refused = false;

            try
            {
                await print.CardAsync(patient.Id, Caller.Guest).ConfigureAwait(false);
            }
            catch (AlfacodeTeam.ServicePlatform.Exceptions.ServiceException exception)
            {
                refused = true;
                Assert.Equal("access.not_permitted", exception.Code);
            }

            Assert.True(refused, "A caller with no role printed a patient card.");
            Assert.Equal(0, await fixture.CountAsync("hms_print_log").ConfigureAwait(false));
        });
    }

    /// <summary>Reception: 'patients' is A and 'visits' is A for the cashier role.</summary>
    private static readonly Caller Clerk = new()
    {
        UserId = "clerk-1",
        Username = "nakato",
        Roles = ["cashier"],
    };

    /// <summary>What the paper says, as one string.</summary>
    private static string Paper(PrintedDocumentDto document) => string.Join("\n", document.Lines);

    private static (PrintService Print, PatientService Patients, VisitService Visits) Services(
        Fixture fixture,
        IPrinterPort? printer = null)
    {
        var patients = new PatientRepository(fixture.Database);
        var visits = new VisitRepository(fixture.Database);
        var vitals = new VitalsRepository(fixture.Database);
        var prints = new PrintLogRepository(fixture.Database);
        var sequence = new NumberSequence(fixture.Database, fixture.Clock);

        return (
            new PrintService(
                patients,
                visits,
                prints,
                new DocumentRepository(fixture.Database),
                new SettingsRepository(fixture.Database),
                new PrinterRegistry(fixture.Database, fixture.Clock),
                new PrintQueue(fixture.Database, fixture.Clock),
                printer ?? new FakePrinter(),
                fixture.Work,
                fixture.Audit,
                fixture.Permits,
                "TST",
                fixture.BranchId),
            new PatientService(patients, sequence, fixture.Work, fixture.Audit, fixture.Permits, "TST"),
            new VisitService(
                visits,
                patients,
                vitals,
                sequence,
                fixture.Work,
                fixture.Audit,
                fixture.Permits,
                "TST"));
    }
}
