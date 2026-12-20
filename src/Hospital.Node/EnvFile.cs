using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Hospital.Node;

/// <summary>
/// The node's settings, read from a file next to it, into the process environment.
/// </summary>
/// <remarks>
/// <para>
/// EVERY SETTING THIS NODE HAS IS AN ENVIRONMENT VARIABLE, and that was already
/// true before this file existed — see <see cref="NodeSettings.FromEnvironment"/>
/// and the kernel's own <c>EnvironmentSettingsSource</c>. What was missing was a
/// way to WRITE them down. A hospital node is installed once by somebody who
/// then leaves, and a configuration that lives only in a shell's history, or in
/// a service manager's registry pane, is a configuration nobody can read back,
/// diff, or copy to the second machine.
/// </para>
/// <para>
/// SO THIS SETS REAL PROCESS VARIABLES rather than handing back a dictionary.
/// Two separate consumers read the environment — this project's settings record
/// and the kernel's config source — and a dictionary would have to be threaded
/// into both, leaving the second one silently reading an environment the first
/// one had already moved on from.
/// </para>
/// <para>
/// THE REAL ENVIRONMENT WINS OVER THE FILE. That ordering is the one that makes
/// <c>HMS_HTTP_PORT=9001 dotnet run</c> mean what it looks like it means, and it
/// is the one every other dotenv reader in the world uses, so it is the one a
/// person arrives expecting. The alternative — file beats shell — has been
/// measured on the PHP side of this system and costs an afternoon every time:
/// the variable is set, <c>echo</c> proves it, and the process ignores it.
/// </para>
/// <para>
/// WHAT IS NEVER PRINTED IS A VALUE. The file holds <c>HMS_SYNC_KEY</c> and a
/// certificate password, and a startup banner ends up in a log file, a
/// screenshot and a support ticket. The report below names FILES and KEYS only.
/// </para>
/// </remarks>
public static class EnvFile
{
    /// <summary>How far up from a starting directory to look for a file.</summary>
    /// <remarks>
    /// SIX IS ENOUGH FOR EVERY REAL LAYOUT and short enough to be bounded.
    /// A built binary sits at <c>src/Hospital.Node/bin/Debug/net10.0/</c>, four
    /// levels under the repository root; an installed one sits beside its own
    /// file. Walking to the filesystem root instead would mean a stray
    /// <c>.env</c> in a home directory configuring a hospital.
    /// </remarks>
    private const int MaxDepth = 6;

    /// <summary>The variable that names a file outright, for a service with no working directory.</summary>
    public const string PathVariable = "HMS_ENV_FILE";

    /// <summary>
    /// Read the configuration file, if there is one, into the process environment.
    /// </summary>
    /// <param name="explicitPath">
    /// A file named outright. Defaults to <see cref="PathVariable"/> from the
    /// environment. A named file that is not there is a FATAL fault, not a
    /// shrug: somebody said where the configuration was, and starting on
    /// defaults instead would be a node that runs with the wrong identity.
    /// </param>
    /// <param name="startDirectory">
    /// Where the search begins. Defaults to the working directory, then the
    /// directory holding this executable — in that order, because a developer
    /// runs from a checkout and a service has no working directory worth the
    /// name (on Windows it is <c>C:\Windows\System32</c>).
    /// </param>
    public static EnvFileLoad Load(string? explicitPath = null, string? startDirectory = null)
    {
        explicitPath ??= Read(PathVariable);

        if (explicitPath is { Length: > 0 })
        {
            var full = Path.GetFullPath(explicitPath);

            if (!File.Exists(full))
            {
                return new EnvFileLoad
                {
                    Fatal =
                    [
                        $"{PathVariable} names \"{full}\", and there is no file there. "
                        + "Correct the path, or unset the variable to search for a .env beside the node.",
                    ],
                };
            }

            return Apply([full]);
        }

        var directory = Find(startDirectory ?? Directory.GetCurrentDirectory())
            ?? Find(AppContext.BaseDirectory);

        if (directory is null)
        {
            return new EnvFileLoad();
        }

        // .env FIRST AND .env.local OVER IT. The committed file is the one the
        // team shares; the local one is the machine's own differences, and it is
        // in .gitignore precisely so it can hold this machine's sync key. A
        // single file would mean every developer editing the shared one and
        // having to remember not to commit it.
        return Apply(
        [
            .. new[] { ".env", ".env.local" }
                .Select(name => Path.Combine(directory, name))
                .Where(File.Exists),
        ]);
    }

    /// <summary>The nearest directory at or above <paramref name="from"/> holding a file we read.</summary>
    private static string? Find(string from)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(from));

        for (var depth = 0; depth < MaxDepth && directory is not null; depth++)
        {
            if (File.Exists(Path.Combine(directory.FullName, ".env"))
                || File.Exists(Path.Combine(directory.FullName, ".env.local")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static EnvFileLoad Apply(IReadOnlyList<string> files)
    {
        var read = new List<string>(files.Count);
        var applied = new List<string>();
        var overridden = new List<string>();
        var problems = new List<string>();

        // THE SNAPSHOT IS WHAT MAKES THE PRECEDENCE WORK. Without it the first
        // file's own keys look like pre-existing environment to the second file,
        // so .env.local could never override .env — it would be reported as
        // "the shell won" for a shell that set nothing.
        var fromTheOutside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in Environment.GetEnvironmentVariables().Keys)
        {
            if (key is string name && Read(name) is { Length: > 0 })
            {
                fromTheOutside.Add(name);
            }
        }

        foreach (var file in files)
        {
            string[] lines;

            try
            {
                lines = File.ReadAllLines(file, Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{file} could not be read: {exception.Message}");

                continue;
            }

            read.Add(file);

            for (var index = 0; index < lines.Length; index++)
            {
                var problem = ApplyLine(
                    lines[index],
                    index == 0,
                    fromTheOutside,
                    applied,
                    overridden);

                if (problem is not null)
                {
                    problems.Add($"{file}:{(index + 1).ToString(CultureInfo.InvariantCulture)} {problem}");
                }
            }

            if (Exposed(file) is { } exposure)
            {
                problems.Add(exposure);
            }
        }

        return new EnvFileLoad
        {
            Files = read,
            Applied = applied,
            Overridden = overridden,
            Problems = problems,
        };
    }

    /// <summary>Applies one line, and returns what is wrong with it, or null.</summary>
    private static string? ApplyLine(
        string raw,
        bool first,
        HashSet<string> fromTheOutside,
        List<string> applied,
        List<string> overridden)
    {
        // THE BOM IS STRIPPED FROM THE FIRST LINE ONLY, which is where a Windows
        // editor puts it. Left in place it becomes part of the first key's name,
        // so HMS_BRANCH_ID is read as absent while being plainly visible in the
        // file — the worst available failure.
        var line = (first ? raw.TrimStart('\uFEFF') : raw).Trim();

        if (line.Length == 0 || line[0] == '#')
        {
            return null;
        }

        if (line.StartsWith("export ", StringComparison.Ordinal))
        {
            line = line["export ".Length..].TrimStart();
        }

        var split = line.IndexOf('=', StringComparison.Ordinal);

        if (split < 0)
        {
            return "has no \"=\", so it sets nothing. Comment it with # or delete it.";
        }

        var key = line[..split].Trim();

        if (!IsName(key))
        {
            return $"\"{key}\" is not a variable name (letters, digits and _, not starting with a digit).";
        }

        var value = Value(line[(split + 1)..]);

        if (fromTheOutside.Contains(key))
        {
            // NOT AN ERROR, AND REPORTED ANYWAY. "I set that variable and it did
            // nothing" is the only confusing outcome this precedence can produce,
            // so the one thing that resolves it is printed without being asked.
            overridden.Add(key);

            return null;
        }

        Environment.SetEnvironmentVariable(key, value);

        if (!applied.Contains(key, StringComparer.Ordinal))
        {
            applied.Add(key);
        }

        return null;
    }

    /// <summary>The value of an assignment: quotes honoured, trailing comment dropped.</summary>
    private static string Value(string raw)
    {
        var value = raw.Trim();

        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            // DOUBLE QUOTES TAKE ESCAPES, because a log directory on Windows is
            // written with backslashes and \n in a banner note has to survive.
            return value[1..^1]
                .Replace("\\n", "\n", StringComparison.Ordinal)
                .Replace("\\r", "\r", StringComparison.Ordinal)
                .Replace("\\t", "\t", StringComparison.Ordinal)
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
        {
            // SINGLE QUOTES ARE LITERAL. This is the form for a password or a
            // sync key: whatever is between them is the value, # and \ included.
            return value[1..^1];
        }

        // AN UNQUOTED TRAILING COMMENT IS DROPPED, and it must be preceded by
        // WHITESPACE to count. Requiring the space is what keeps a password of
        // "sec#ret" intact while still allowing "8787  # the default" to mean
        // 8787 — a bare # being a comment anywhere would silently truncate the
        // one kind of value nobody can see is wrong.
        var hash = value.IndexOf('#', StringComparison.Ordinal);

        while (hash > 0)
        {
            if (char.IsWhiteSpace(value[hash - 1]))
            {
                return value[..hash].TrimEnd();
            }

            hash = value.IndexOf('#', hash + 1);
        }

        return value;
    }

    private static bool IsName(string key)
    {
        if (key.Length == 0 || char.IsAsciiDigit(key[0]))
        {
            return false;
        }

        foreach (var character in key)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether this file is readable by people who are not its owner.
    /// </summary>
    /// <remarks>
    /// IT HOLDS A SYNC KEY, and that key is the whole of what authenticates this
    /// branch to the cloud — anybody who reads it can push rows as this hospital.
    /// A warning rather than a refusal, because a fresh <c>git clone</c> and
    /// every editor that writes a new file produce 0644 on macOS and Linux, so
    /// refusing would mean the node does not start the first time anybody tries
    /// it, for a reason that is not yet a real exposure on a single-user laptop.
    /// </remarks>
    private static string? Exposed(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            // THE POSIX BITS DO NOT DESCRIBE AN ACL, so reading them here would
            // report whatever .NET synthesises rather than who can open the file.
            return null;
        }

        try
        {
            var mode = File.GetUnixFileMode(file);
            var open = mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            return open == 0
                ? null
                : $"{file} is readable by other accounts on this machine and it holds HMS_SYNC_KEY. "
                    + $"Run: chmod 600 \"{file}\"";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Write the settings template beside the node, for somebody who has none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS EXISTS BECAUSE A DOWNLOADED EXECUTABLE HAS NO SETTINGS AND NO WAY
    /// TO LEARN WHAT THEY ARE. A single-file node double-clicked on a clinic PC
    /// found no <c>.env</c>, printed the list of things it was never told, and
    /// closed its own window before anybody could read it — so the whole report
    /// was "a black window appeared and nothing happened". The template that
    /// ships in the zip answers every one of those questions, and the person
    /// holding the bare <c>.exe</c> was the one person who did not have it.
    /// </para>
    /// <para>
    /// SO THE TEMPLATE IS COMPILED IN, the same decision and the same reason as
    /// the console's own HTML: there is no state where the node runs and the
    /// file explaining how to configure it is missing. It is written only when
    /// no configuration was found at all — never over one that exists, because
    /// the file it would overwrite is a branch's identity and its sync key.
    /// </para>
    /// <para>
    /// IT CARRIES NO SECRET AND IT NEVER WILL. <c>HMS_SYNC_KEY</c> and
    /// <c>HMS_BRANCH_ID</c> are blank in it, as they are in the repository's own
    /// copy: a template with a real key in it would hand every download the
    /// credential of whichever branch it was generated from. The file is still
    /// created at 0600 on POSIX, because the next thing that happens to it is
    /// somebody pasting a key into it.
    /// </para>
    /// </remarks>
    /// <param name="directory">
    /// Where to write it. Defaults to the directory holding this executable,
    /// which for a published single-file node is where the person put the
    /// <c>.exe</c> — and is one of the two places <see cref="Load"/> looks.
    /// </param>
    public static EnvTemplateWrite WriteTemplate(string? directory = null)
    {
        var folder = directory ?? AppContext.BaseDirectory;
        var path = Path.Combine(folder, ".env");

        if (File.Exists(path))
        {
            return new EnvTemplateWrite { Path = path, Existed = true };
        }

        try
        {
            // A HEADER, BECAUSE THE TEMPLATE'S OWN OPENS WITH "copy this file
            // to .env". That instruction is right for the copy in the zip and
            // in the repository, and wrong for this one — this IS the .env, and
            // a person told to copy it has every reason to think nothing has
            // happened yet. The rest of the file is kept verbatim so there is
            // still only one place a setting is documented.
            var preamble = string.Join(
                "\n",
                "# ── Created by Hospital.Node, because this machine had no settings file ──",
                "#",
                "# THIS IS THE FILE TO EDIT. Fill in HMS_BRANCH_ID below, then run",
                "# \"Hospital.Node check\" to see what the node makes of it.",
                "#",
                "# It will hold HMS_SYNC_KEY, which is what authenticates this branch to",
                "# the cloud — so keep it readable only by you. The notes below are the",
                "# shipped template's, and where they say \"copy this file\" they mean the",
                "# .env.example that travels in the zip.",
                "",
                "");

            // NEWLINES FOR THE MACHINE IT LANDS ON. The one certain reader of
            // this file is a person opening it in whatever editor the clinic PC
            // has, and on Windows that has historically meant one unreadable
            // line.
            var text = (preamble + Template).ReplaceLineEndings(Environment.NewLine);

            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return new EnvTemplateWrite { Path = path, Written = true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // PROGRAM FILES IS NOT WRITABLE BY THE PERSON WHO DOUBLE-CLICKED.
            // That is the commonest failure here and it is not worth a crash:
            // the caller prints the path and the person creates the file.
            return new EnvTemplateWrite { Path = path, Error = exception.Message };
        }
    }

    /// <summary>
    /// Write settings back to the file, keeping everything else in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A MERGE AND NOT A REWRITE. The file somebody is editing may hold keys
    /// this build knows nothing about — a setting added by a later version, a
    /// note the person who installed the machine left for the next one — and a
    /// setup screen that silently dropped them would be a worse tool than the
    /// text editor it replaces. A key already present is changed IN PLACE, so
    /// the comment above it still describes the line below it.
    /// </para>
    /// <para>
    /// A VALUE OF <see langword="null"/> REMOVES THE KEY. That is how the setup
    /// screen turns a setting off: writing <c>KEY=</c> instead would leave an
    /// ACTIVE empty value, which for <c>HMS_TLS_PFX</c> is the difference
    /// between "no certificate configured" and "a certificate at the empty
    /// path", and the second is a node that will not start.
    /// </para>
    /// <para>
    /// THE FILE IS WRITTEN WHOLE AND THEN MOVED OVER THE OLD ONE. A node whose
    /// machine loses power mid-write would otherwise come back to a settings
    /// file truncated at whatever byte it reached, having forgotten its branch
    /// — which is the one piece of state here that cannot be guessed back.
    /// </para>
    /// <para>
    /// AND IT IS 0600 ON ANYTHING BUT WINDOWS. This file holds
    /// <c>HMS_SYNC_KEY</c>, which is what authenticates this branch to the
    /// cloud, and a certificate password beside it.
    /// </para>
    /// </remarks>
    /// <param name="values">
    /// Keys to set. A null value removes the key instead of emptying it.
    /// </param>
    /// <param name="path">The file to write. Defaults to <c>.env</c> beside the node.</param>
    public static EnvTemplateWrite Save(
        IReadOnlyDictionary<string, string?> values,
        string? path = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        var target = path ?? Path.Combine(AppContext.BaseDirectory, ".env");
        var existed = File.Exists(target);

        try
        {
            var lines = existed
                ? new List<string>(File.ReadAllLines(target))
                : Header();

            var written = new HashSet<string>(StringComparer.Ordinal);

            for (var i = lines.Count - 1; i >= 0; i--)
            {
                var key = KeyOf(lines[i]);

                if (key is null || !values.TryGetValue(key, out var value))
                {
                    continue;
                }

                // LAST OCCURRENCE WINS, AND THE EARLIER ONES GO. `Load` applies
                // a file top to bottom, so a duplicated key is decided by the
                // last line — and leaving an older copy above the one just
                // changed would show the person a value the node does not use.
                if (!written.Add(key))
                {
                    lines.RemoveAt(i);

                    continue;
                }

                if (value is null)
                {
                    lines.RemoveAt(i);
                }
                else
                {
                    lines[i] = key + "=" + Quoted(value);
                }
            }

            var added = new List<string>();

            foreach (var (key, value) in values)
            {
                if (value is not null && !written.Contains(key))
                {
                    added.Add(key + "=" + Quoted(value));
                }
            }

            if (added.Count > 0)
            {
                lines.Add("");
                lines.Add("# ── Set from the setup screen ──");
                lines.AddRange(added);
            }

            var text = string.Join(Environment.NewLine, lines).TrimEnd() + Environment.NewLine;
            var staging = target + ".new";

            File.WriteAllText(staging, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (!OperatingSystem.IsWindows())
            {
                // BEFORE THE MOVE, not after it: between the two there would be
                // a moment when the key was on disk world-readable.
                File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(staging, target, overwrite: true);

            return new EnvTemplateWrite { Path = target, Written = true, Existed = existed };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // PROGRAM FILES IS NOT WRITABLE BY THE PERSON WHO DOUBLE-CLICKED,
            // and that is the commonest failure here. The caller shows the path
            // and the message rather than crashing a setup screen.
            return new EnvTemplateWrite { Path = target, Error = exception.Message, Existed = existed };
        }
    }

    /// <summary>The <c>KEY</c> of a <c>KEY=value</c> line, or null for anything else.</summary>
    /// <remarks>
    /// A COMMENTED-OUT SETTING IS NOT A SETTING. <c>#HMS_HTTP_PORT=9001</c> is
    /// somebody's note, and rewriting its value in place would turn a note into
    /// a live setting — while still looking commented out to the next reader,
    /// because the hash would be part of the key.
    /// </remarks>
    private static string? KeyOf(string line)
    {
        var text = line.AsSpan().TrimStart();

        if (text.IsEmpty || text[0] == '#')
        {
            return null;
        }

        var equals = text.IndexOf('=');

        if (equals <= 0)
        {
            return null;
        }

        var key = text[..equals].Trim();

        foreach (var character in key)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
            {
                return null;
            }
        }

        return key.ToString();
    }

    /// <summary>
    /// A value as the reader will take it back.
    /// </summary>
    /// <remarks>
    /// QUOTED ONLY WHERE IT HAS TO BE, because an unquoted value is what every
    /// other line in the shipped template looks like and the file is read by
    /// people. A leading or trailing space, a quote mark or a <c>#</c> are the
    /// three that change meaning — the last one because the rest of the line
    /// would be read as a comment.
    /// </remarks>
    private static string Quoted(string value)
    {
        var needs = value.Length != value.Trim().Length
            || value.Contains('#', StringComparison.Ordinal)
            || value.Contains('"', StringComparison.Ordinal)
            || value.Contains('\'', StringComparison.Ordinal);

        return needs
            ? "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
                           .Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
    }

    private static List<string> Header() =>
    [
        "# ── Hospital.Node settings, written by the setup screen ──",
        "#",
        "# This file holds HMS_SYNC_KEY, which is what authenticates this branch",
        "# to the cloud. Keep it readable only by the account the node runs as.",
        "#",
        "# Every setting here is an environment variable, and a real environment",
        "# variable WINS over this file. See .env.example for what each one does.",
        "",
    ];

    /// <summary>The settings template this node carries, as shipped in .env.example.</summary>
    /// <remarks>
    /// ONE SOURCE OF TRUTH WITH THE REPOSITORY'S FILE. The csproj embeds
    /// <c>.env.example</c> itself rather than a copy, so a setting documented
    /// there is documented here, and the zip's template and the one this writes
    /// are the same bytes.
    /// </remarks>
    public static string Template
    {
        get
        {
            using var stream = typeof(EnvFile).Assembly.GetManifestResourceStream(TemplateResource)
                ?? throw new InvalidOperationException(
                    $"The settings template [{TemplateResource}] is not in this build. "
                    + "See the EmbeddedResource in Hospital.Node.csproj.");

            using var reader = new StreamReader(stream, Encoding.UTF8);

            return reader.ReadToEnd();
        }
    }

    /// <summary>The embedded name of the template. Must match the csproj's LogicalName.</summary>
    private const string TemplateResource = "settings/env.example";

    private static string? Read(string key)
    {
        var value = Environment.GetEnvironmentVariable(key);

        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

/// <summary>What reading the configuration file did, in terms a banner can print.</summary>
public sealed record EnvFileLoad
{
    /// <summary>The files read, in the order they were applied.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Variables this file set. Names only — never a value.</summary>
    public IReadOnlyList<string> Applied { get; init; } = [];

    /// <summary>Variables the file mentions and the real environment had already set.</summary>
    public IReadOnlyList<string> Overridden { get; init; } = [];

    /// <summary>Lines that set nothing, and files that are too widely readable.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Faults that must stop the node rather than be printed and passed.</summary>
    public IReadOnlyList<string> Fatal { get; init; } = [];

    /// <summary>The one line a startup banner shows for this.</summary>
    public string Summary => Files.Count == 0
        ? "none — every setting came from the environment"
        : string.Join(
            ", ",
            Files.Select(Path.GetFileName))
            + $" ({Applied.Count.ToString(CultureInfo.InvariantCulture)} set"
            + (Overridden.Count == 0
                ? ")"
                : $", {Overridden.Count.ToString(CultureInfo.InvariantCulture)} overridden by the environment)");

    /// <summary>Where the file was, for the banner's second line.</summary>
    public string? Directory => Files.Count == 0 ? null : Path.GetDirectoryName(Files[0]);
}

/// <summary>What writing the settings template did.</summary>
public sealed record EnvTemplateWrite
{
    /// <summary>Where the file is, or would have been.</summary>
    public required string Path { get; init; }

    /// <summary>A file was created.</summary>
    public bool Written { get; init; }

    /// <summary>There was already one there, and it was left alone.</summary>
    public bool Existed { get; init; }

    /// <summary>Why it could not be written, if it could not.</summary>
    public string? Error { get; init; }
}
