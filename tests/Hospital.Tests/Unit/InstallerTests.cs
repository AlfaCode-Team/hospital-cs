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

        tests.Add("installer", "a cloud address needs no scheme and no port", () =>
        {
            // A hospital's server network is reached as a bare name. Both schemes
            // are offered, https first, and a typed port is kept.
            Assert.Equal(
                "https://redsea.hms.local|http://redsea.hms.local",
                string.Join("|", NodeCustomActions.CloudUrl.Candidates("redsea.hms.local")));
            Assert.Equal(
                "https://redsea.hms.local:8411|http://redsea.hms.local:8411",
                string.Join("|", NodeCustomActions.CloudUrl.Candidates(" redsea.hms.local:8411/ ")));
            Assert.Equal(
                "https://192.168.1.20|http://192.168.1.20",
                string.Join("|", NodeCustomActions.CloudUrl.Candidates("192.168.1.20")));

            return Task.CompletedTask;
        });

        tests.Add("installer", "a cloud address with a scheme is kept, and tidied to the form the node stores", () =>
        {
            // One candidate only: somebody who typed http:// meant it. The
            // scheme's own port is dropped, and so is a console page copied from
            // the browser's address bar, because the node appends /api/hms/… to it.
            Assert.Equal("http://redsea.hms.local", Only("http://redsea.hms.local:80/"));
            Assert.Equal("https://redsea.hkm-hsm.com", Only("https://redsea.hkm-hsm.com:443/app"));
            Assert.Equal("https://redsea.hkm-hsm.com", Only("https://redsea.hkm-hsm.com/auth/login"));
            Assert.Equal("http://10.0.0.5:8080", Only("http://10.0.0.5:8080"));
            Assert.Equal("https://example.org/hospital", Only("https://example.org/hospital/"));

            Assert.Equal(0, NodeCustomActions.CloudUrl.Candidates("").Count);
            Assert.Equal(0, NodeCustomActions.CloudUrl.Candidates("not an address").Count);
            Assert.Equal(0, NodeCustomActions.CloudUrl.Candidates("ftp://redsea.hms.local").Count);

            return Task.CompletedTask;
        });

        tests.Add("installer", "a first install reaches the Connect page, and its password never leaves the UI", () =>
        {
            var folder = Path.Combine(RepoRoot(), "installer", "windows");
            var dialogs = Flat(File.ReadAllText(Path.Combine(folder, "BranchSettingsDlg.wxs")));
            var lookup = File.ReadAllText(Path.Combine(folder, "CustomActions", "BranchLookup.cs"));

            // A fragment nobody publishes to is dropped without a word - which is
            // how the branch page once went missing from every install.
            Assert.Contains(dialogs,
                "<Publish Dialog=\"InstallDirDlg\" Control=\"Next\" Event=\"NewDialog\" Value=\"ConnectCloudDlg\"");
            Assert.Contains(dialogs,
                "<Publish Dialog=\"ConnectCloudDlg\" Control=\"Next\" Event=\"DoAction\" Value=\"FindBranches\"");
            Assert.Contains(dialogs,
                "<Publish Dialog=\"PickBranchDlg\" Control=\"Next\" Event=\"DoAction\" Value=\"UseBranch\"");

            // Hidden keeps it out of a verbose log; NOT Secure keeps it out of
            // the elevated half of the install, which has no use for it.
            Assert.Contains(dialogs, "<Property Id=\"HMS_CLOUD_PASSWORD\" Hidden=\"yes\" />");
            Assert.Contains(dialogs, "Property=\"HMS_CLOUD_PASSWORD\" Password=\"yes\"");

            // The DllEntry names must be real [CustomAction] methods, or Next
            // on the Connect page ends the installation.
            foreach (var entry in new[] { "FindBranches", "UseBranch" })
            {
                Assert.Contains(dialogs, $"DllEntry=\"{entry}\"");
                Assert.Contains(lookup, $"public static ActionResult {entry}(Session session)");
            }

            // The list's built-in row is the one FindBranches never deletes.
            Assert.Contains(dialogs, "<ListItem Value=\"manual\"");
            Assert.Contains(lookup, "private const string Manual = \"manual\";");

            return Task.CompletedTask;
        });
    }

    private static string Only(string typed)
    {
        var candidates = NodeCustomActions.CloudUrl.Candidates(typed);
        Assert.Equal(1, candidates.Count, $"'{typed}' should give exactly one address.");
        return candidates[0];
    }

    /// <summary>The .wxs with every run of whitespace made one space, so attribute wrapping does not matter.</summary>
    private static string Flat(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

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
