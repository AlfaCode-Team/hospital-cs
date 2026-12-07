using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Hospital.Tests.Unit;

/// <summary>
/// What this node deliberately does NOT do.
/// </summary>
/// <remarks>
/// <para>
/// A TEST FOR AN ABSENCE, which is unusual and is the point. "This is a tenant
/// node with no administration in it" is a decision that erodes one convenient
/// endpoint at a time — somebody needs to deactivate a user at the branch, and
/// the shortest path is an action here. Every one of those is also a second place
/// that answers a question the cloud already owns, and for passwords it is a
/// second place that would need a hash this node refuses to hold.
/// </para>
/// <para>
/// So the manifests are read and checked, rather than the intention being written
/// in a comment that a new action would not disturb.
/// </para>
/// </remarks>
public static class ScopeTests
{
    /// <summary>
    /// Action-name fragments that mean administration rather than hospital work.
    /// </summary>
    /// <remarks>
    /// Deliberately crude. A precise list would need to know every action the
    /// cloud has; this only has to be loud when something administrative appears
    /// here, and a false positive is a thirty-second conversation with this list.
    /// </remarks>
    private static readonly string[] Administrative =
    [
        "admin",
        "password",
        "user.create", "user.update", "user.delete", "user.deactivate",
        "user.unlock", "user.add", "user.edit",
        "role.", "roles.",
        "settings.set", "settings.save", "settings.update",
        "branch.create", "branch.update", "branch.delete", "sync-key",
        "rota", "leave", "staff", "schedule.create", "payroll",
    ];

    public static void Register(TestRegistry tests)
    {
        tests.Add("scope", "no module declares an administrative action", async () =>
        {
            await Task.CompletedTask;

            foreach (var (module, actions) in ActionsPerModule())
            {
                foreach (var action in actions)
                {
                    foreach (var forbidden in Administrative)
                    {
                        Assert.False(
                            action.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                            $"Module [{module}] declares action [{action}], which looks administrative. "
                            + "A branch node does the hospital's work and administers nothing — that belongs "
                            + "in the cloud. If this is a false positive, narrow ScopeTests.Administrative.");
                    }
                }
            }
        });

        tests.Add("scope", "the three modules are the whole of this node", async () =>
        {
            await Task.CompletedTask;

            var modules = new List<string>();

            foreach (var (module, _) in ActionsPerModule())
            {
                modules.Add(module);
            }

            modules.Sort(StringComparer.Ordinal);

            // A FOURTH MODULE IS NOT FORBIDDEN — it is a decision worth making on
            // purpose. This test is what makes somebody make it.
            Assert.Equal("access,clinical,sync", string.Join(",", modules));
        });

        tests.Add("scope", "nothing on this node can change a password", async () =>
        {
            await Task.CompletedTask;

            // THE ONE ABSENCE WITH TEETH. A branch replica holds no password hash
            // (SyncRedaction strips it), so a password-change action here could
            // only either reintroduce a local hash or pretend to be local while
            // writing to the cloud. Both are worse than sending the user to the
            // cloud's own screen.
            foreach (var (module, actions) in ActionsPerModule())
            {
                foreach (var action in actions)
                {
                    Assert.False(
                        action.Contains("password", StringComparison.OrdinalIgnoreCase),
                        $"Module [{module}] declares [{action}].");
                }
            }
        });
    }

    /// <summary>
    /// Every module's declared action names, read from its embedded manifest.
    /// </summary>
    /// <remarks>
    /// THE MANIFEST, NOT THE CODE. module.json is the single source of truth the
    /// kernel boots from, so a controller method nothing declares is unreachable
    /// and a declared action that does not exist fails the boot. Reading the
    /// manifest therefore reads exactly the node's reachable surface.
    /// </remarks>
    private static IEnumerable<(string Module, List<string> Actions)> ActionsPerModule()
    {
        Assembly[] assemblies =
        [
            typeof(Hospital.Access.AccessModule).Assembly,
            typeof(Hospital.Sync.SyncModule).Assembly,
            typeof(Hospital.Clinical.ClinicalModule).Assembly,
        ];

        foreach (var assembly in assemblies)
        {
            using var stream = assembly.GetManifestResourceStream("module.json")
                ?? throw new InvalidOperationException(
                    $"{assembly.GetName().Name} embeds no module.json, so the kernel could not boot it.");

            using var reader = new StreamReader(stream);
            using var document = JsonDocument.Parse(reader.ReadToEnd());

            var root = document.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";
            var actions = new List<string>();

            if (root.TryGetProperty("actions", out var declared)
                && declared.ValueKind == JsonValueKind.Array)
            {
                foreach (var action in declared.EnumerateArray())
                {
                    if (action.TryGetProperty("name", out var action_name)
                        && action_name.GetString() is { Length: > 0 } text)
                    {
                        actions.Add(text);
                    }
                }
            }

            yield return (name, actions);
        }
    }
}
