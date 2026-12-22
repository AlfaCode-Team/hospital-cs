using System;
using System.IO;
using System.Threading.Tasks;

namespace Hospital.Tests.Unit;

/// <summary>
/// The Windows installer's one piece of compiled code, read as files.
/// </summary>
/// <remarks>
/// The MSI is only built on Windows, so these guard the SOURCES the release
/// builds it from — on every platform the suite runs on.
/// </remarks>
public static class InstallerTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("installer", "the branch id check pins .NET 4, so a PC with .NET 3.5 can still install", () =>
        {
            // Without CustomAction.config the DTF loader binds the OLDEST CLR on
            // the machine. On a PC with .NET 3.5 enabled that is CLR 2.0, the
            // net472 check fails to load, and the installer "ends prematurely"
            // the moment Next is pressed on the branch page.
            var folder = Path.Combine(RepoRoot(), "installer", "windows", "CustomActions");

            var config = File.ReadAllText(Path.Combine(folder, "CustomAction.config"));
            Assert.True(
                config.Contains("<supportedRuntime version=\"v4.0\"", StringComparison.Ordinal),
                "CustomAction.config no longer names the v4.0 runtime.");

            var project = File.ReadAllText(Path.Combine(folder, "NodeCustomActions.csproj"));
            Assert.True(
                project.Contains("Include=\"CustomAction.config\"", StringComparison.Ordinal),
                "CustomAction.config is not copied beside the check, so it is not packed into the .CA.dll.");

            return Task.CompletedTask;
        });
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hospital.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Hospital.slnx) was not found above the test binaries.");
    }
}
