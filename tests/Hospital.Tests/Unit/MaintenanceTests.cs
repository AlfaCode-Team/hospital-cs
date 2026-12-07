using System;
using System.IO;
using System.Threading.Tasks;
using Hospital.Data;

namespace Hospital.Tests.Unit;

/// <summary>
/// Backing a branch up, checking it, and reclaiming its space.
/// </summary>
/// <remarks>
/// THE ROWS WRITTEN SINCE THE LAST SYNC EXIST NOWHERE ELSE. Everything else on
/// a node is a copy of something the cloud also holds, so these three verbs are
/// the only protection a day's registrations have — and a backup command that
/// silently produced an unopenable file would look exactly like one that worked.
/// </remarks>
public static class MaintenanceTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("maintenance", "a backup is one file that opens and holds the rows", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            await fixture
                .SeedAsync(
                    "hms_patients",
                    "p-1",
                    1,
                    "2026-01-02 03:04:05",
                    ("patient_no", "P-1"),
                    ("full_name", "Backup Test"))
                .ConfigureAwait(false);

            var target = Path.Combine(fixture.Folder, "copy.db");
            var result = await Maintenance.BackupAsync(fixture.Database, target).ConfigureAwait(false);

            Assert.True(result.Succeeded, result.Problem ?? "");
            Assert.True(File.Exists(target), "The backup file is not there.");
            Assert.True(result.Bytes > 0);

            // NO -wal BESIDE IT, which is the entire reason this is VACUUM INTO
            // and not File.Copy. A copied WAL database restores to a state
            // nobody ever saw, or does not open at all.
            Assert.False(File.Exists(target + "-wal"), "The backup left a WAL file beside it.");
            Assert.False(File.Exists(target + "-shm"));

            // AND IT OPENS, AND THE ROW IS IN IT. "A file of the right size
            // appeared" is what a broken backup also looks like.
            await using var restored = new SqliteDatabasePort(target, readOnly: true);

            var name = await restored
                .ScalarAsync<string>("SELECT full_name FROM hms_patients WHERE id = :id",
                    new System.Collections.Generic.Dictionary<string, object?>(1) { ["id"] = "p-1" })
                .ConfigureAwait(false);

            Assert.Equal("Backup Test", name);
        });

        tests.Add("maintenance", "a backup never overwrites one that is already there", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var target = Path.Combine(fixture.Folder, "taken.db");

            await File.WriteAllTextAsync(target, "an earlier backup").ConfigureAwait(false);

            var result = await Maintenance.BackupAsync(fixture.Database, target).ConfigureAwait(false);

            Assert.False(result.Succeeded, "The second run overwrote the first run's output.");

            // THE OLDER FILE IS THE ONE WORTH KEEPING, because the case where
            // this happens is "I ran it again because I was not sure the first
            // one worked".
            Assert.Equal("an earlier backup", await File.ReadAllTextAsync(target).ConfigureAwait(false));
        });

        tests.Add("maintenance", "a fresh node verifies sound and complete", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            var result = await Maintenance.VerifyAsync(fixture.Database).ConfigureAwait(false);

            Assert.True(result.IsSound, string.Join("; ", result.Structural));
            Assert.True(result.IsClean, string.Join("; ", result.Dangling));
            Assert.True(result.Bytes > 0, "A verified database reported no size at all.");
        });

        tests.Add("maintenance", "a row whose parent has not arrived is reported, not called damage", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            // WHAT A BATCHED PULL ACTUALLY PRODUCES: the visit landed, its
            // patient is in the next batch. The schema declares NO foreign keys
            // — PRAGMA foreign_key_check is empty whatever state this database
            // is in — so this is the check that has to find it.
            await fixture
                .SeedAsync(
                    "hms_visits",
                    "v-1",
                    1,
                    "2026-01-02 03:04:05",
                    ("patient_id", "not-here-yet"),
                    ("visit_no", "V-1"),
                    ("status", "waiting_triage"),
                    ("type", "opd"))
                .ConfigureAwait(false);

            var result = await Maintenance.VerifyAsync(fixture.Database).ConfigureAwait(false);

            // SOUND BUT NOT CLEAN, and the distinction is the point: a failing
            // disk and a half-finished sync are different problems, and calling
            // the second one damage sends somebody to replace good hardware.
            Assert.True(result.IsSound, "An incomplete reference was reported as file damage.");
            Assert.False(result.IsClean, "The orphaned visit was not noticed.");
            Assert.Equal(1, result.Dangling.Count);

            Assert.True(
                result.Dangling[0].Contains("hms_patients", StringComparison.Ordinal),
                "The report does not say which parent is missing: " + result.Dangling[0]);
        });

        tests.Add("maintenance", "compacting reclaims what deleted rows left behind", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            // Enough rows that the freed pages are measurable rather than
            // rounding: a hundred patients with a kilobyte of notes each.
            for (var index = 0; index < 100; index++)
            {
                await fixture
                    .SeedAsync(
                        "hms_patients",
                        "bulk-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        1,
                        "2026-01-02 03:04:05",
                        ("patient_no", "P-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        ("full_name", "Bulk " + index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        ("notes", new string('x', 1024)))
                    .ConfigureAwait(false);
            }

            await fixture.Database.ExecuteAsync("DELETE FROM hms_patients").ConfigureAwait(false);

            var before = await Maintenance.VerifyAsync(fixture.Database).ConfigureAwait(false);

            Assert.True(
                before.ReclaimableBytes > 0,
                "Deleting a hundred rows freed no pages, so this test is not measuring anything.");

            var compacted = await Maintenance.CompactAsync(fixture.Database).ConfigureAwait(false);

            Assert.True(compacted.Succeeded, compacted.Problem ?? "");
            Assert.True(compacted.Reclaimed > 0, "VACUUM gave nothing back.");

            var after = await Maintenance.VerifyAsync(fixture.Database).ConfigureAwait(false);

            Assert.Equal(0L, after.ReclaimableBytes, "There are still free pages after a VACUUM.");
            Assert.True(after.IsSound, "The database is not sound after being compacted.");
        });

        tests.Add("maintenance", "neither verb runs inside an open transaction", async () =>
        {
            await using var fixture = await Fixture.CreateAsync().ConfigureAwait(false);

            await fixture.Database.BeginTransactionAsync().ConfigureAwait(false);

            try
            {
                // SQLITE REFUSES VACUUM INSIDE A TRANSACTION, and its own message
                // says nothing about which caller left one open. Caught here so
                // the answer names the cause.
                var backup = await Maintenance
                    .BackupAsync(fixture.Database, Path.Combine(fixture.Folder, "never.db"))
                    .ConfigureAwait(false);

                Assert.False(backup.Succeeded);
                Assert.True(
                    backup.Problem!.Contains("transaction", StringComparison.OrdinalIgnoreCase),
                    "The refusal does not mention the open transaction: " + backup.Problem);

                Assert.False(File.Exists(Path.Combine(fixture.Folder, "never.db")));

                var compact = await Maintenance.CompactAsync(fixture.Database).ConfigureAwait(false);

                Assert.False(compact.Succeeded);
            }
            finally
            {
                await fixture.Database.RollbackAsync().ConfigureAwait(false);
            }
        });

        tests.Add("maintenance", "sizes are written the way a console reads them", async () =>
        {
            await Task.CompletedTask;

            Assert.Equal("512 B", Maintenance.Readable(512));
            Assert.Equal("1 KB", Maintenance.Readable(1024));
            Assert.Equal("1.5 KB", Maintenance.Readable(1536));
            Assert.Equal("2 MB", Maintenance.Readable(2 * 1024 * 1024));
            Assert.Equal("1.5 GB", Maintenance.Readable((long)(1.5 * 1024 * 1024 * 1024)));
        });
    }
}
