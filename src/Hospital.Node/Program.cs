using System.Globalization;
using AlfacodeTeam.ServicePlatform;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hkm.Plugin.Http;
using Hkm.Plugin.Http.Api.Contracts;
using Hkm.Plugin.Http.Protocol;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.Json;
using Hkm.Plugin.ServiceHost;
using Hkm.Plugin.ServiceHost.Api.Contracts;
using Hkm.Plugin.Transport;
using Hkm.Plugin.Tls;
using Hkm.Plugin.Transport.Api.Contracts;
using Hospital.Access;
using Hospital.Clinical;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Data.Printing;
using Hospital.Node;
using Hospital.Screens;
using Hospital.Sync;
using Hospital.Sync.Api.Contracts;

// ─────────────────────────────────────────────────────────────────────────────
// A hospital branch node: works offline, syncs when it can.
//
//   Hospital.Node               (or "run") serve, and sync on a timer
//   Hospital.Node check         report the configuration and the local store
//   Hospital.Node sync          exchange with the cloud once, now, and exit
//   Hospital.Node backup [path] write a consistent copy of the branch database
//   Hospital.Node verify        check the file and the data, and exit non-zero on a fault
//   Hospital.Node compact       reclaim the space deleted rows left behind
//   Hospital.Node install       register with the service manager
//   Hospital.Node start | stop | restart | status | uninstall
//
// install/start/stop are Windows (Service Control Manager) and macOS (launchd).
// On Linux "run" is the supported path and stops cleanly on SIGTERM — write a
// systemd unit that invokes it. See the README.
// ─────────────────────────────────────────────────────────────────────────────

// BEFORE ANYTHING READS THE ENVIRONMENT, because this puts things IN it. Every
// setting below is an environment variable; EnvFile only lets somebody write
// them down in a file next to the node instead of into a shell that forgets.
// Real environment variables still win over the file — see EnvFile.
var configuration = EnvFile.Load();
var settings = NodeSettings.FromEnvironment();
var owned = new List<IAsyncDisposable>();
NodeBinding? binding = null;

var options = new ServiceHostOptions
{
    Name = "hkm-hospital-" + LocalStore.Slug(settings.BranchCode),
    DisplayName = $"HKM Hospital Node ({settings.BranchCode})",
    Description =
        "A hospital branch node. Serves the clinical API from a local database so the "
        + "hospital keeps working without a network, and synchronises with the cloud when "
        + "one is available.",

    // ABSOLUTE. A Windows service's working directory is C:\Windows\System32, so a
    // relative log path would write there or fail on permissions.
    LogDirectory = settings.LogDirectory ?? Path.GetDirectoryName(Path.GetFullPath(settings.DatabasePath)),

    // Shorter than nothing in particular, but longer than the transport's own
    // drain, so the transport finishes first and the deadline the service manager
    // sees is one deadline rather than the tighter of two.
    StopTimeout = TimeSpan.FromSeconds(25),
};

var logger = ServiceHost.CreateLogger(options, minimum: LogLevel.Info);

// Two verbs of our own, handled BEFORE the service verbs so neither needs an
// installed service to exist. Both report and exit.
var verb = args.Length > 0 ? args[0].TrimStart('-', '/').ToLowerInvariant() : "run";

try
{
    if (verb is "check" or "sync")
    {
        return await RunOnceAsync(verb).ConfigureAwait(false);
    }

    // THE MAINTENANCE VERBS DO NOT NEED A CONFIGURED NODE, only a database.
    // Somebody recovering a machine has the file and not necessarily the
    // environment that was set on it, and "set HMS_BRANCH_ID before you may
    // take a backup" would be the worst possible moment to insist.
    if (verb is "backup" or "verify" or "compact" or "vacuum")
    {
        return await MaintainAsync(verb, args).ConfigureAwait(false);
    }

    // WHAT A MISCONFIGURED NODE DOES IS REFUSE TO START, LOUDLY. The alternative —
    // starting with no branch id — is a node that serves every screen correctly
    // and writes rows the cloud attributes to a branch that does not exist.
    // THE CONFIGURATION FILE'S OWN FAULTS COME FIRST, because a node told where
    // its settings were and unable to find them has not "defaulted" — it has
    // adopted an identity nobody chose, and every row it writes carries it.
    var problems = new List<string>(configuration.Fatal);

    problems.AddRange(settings.Problems());

    // THE BIND IS RESOLVED BEFORE THE HOST IS BUILT, so a refusal to serve
    // patient records in clear text is printed in the same report as a missing
    // branch id — with the variable that fixes it — rather than thrown from
    // inside composition where a service manager would record it as a crash.
    var (resolved, bindProblem) = NodeBinding.Resolve(settings, logger);

    if (bindProblem is not null)
    {
        problems.Add(bindProblem);
    }

    if (problems.Count > 0)
    {
        Console.Error.WriteLine("This node is not configured yet:");
        Console.Error.WriteLine();

        foreach (var problem in problems)
        {
            Console.Error.WriteLine("  - " + problem);
        }

        Console.Error.WriteLine();

        // ── THE FILE TO EDIT, NAMED — AND CREATED IF THERE IS NONE ──────────
        //
        // "Set them in the environment" is an instruction for somebody who
        // already knows this node reads a .env. The person meeting this message
        // has a single downloaded executable, and the three cases below are the
        // three things they can usefully be told: here is the file I just made
        // you, here is the file you already have, or — for a service, which has
        // nobody watching — the variable to set.
        if (configuration.Files.Count > 0)
        {
            // THE FILE IS FOUND AND STILL INCOMPLETE, which is the SECOND run:
            // the template was written, and the branch id was not filled in. The
            // path is what makes that actionable, and it is not always where the
            // person expects — Load searches parent directories too.
            Console.Error.WriteLine($"Fill them in at {configuration.Files[^1]}, then run \"Hospital.Node check\".");
        }
        else if (Environment.UserInteractive)
        {
            // NOT FOR A SERVICE. UserInteractive is false under the Windows
            // service manager, and a service that writes into its own Program
            // Files folder on every failed start is a different fault from the
            // one being fixed. An MSI-installed node already has its .env,
            // written by configure.ps1 before the service was ever registered.
            var template = EnvFile.WriteTemplate();

            if (template.Written)
            {
                Console.Error.WriteLine($"A settings file has been created for you: {template.Path}");
                Console.Error.WriteLine("Open it, fill in HMS_BRANCH_ID, then run \"Hospital.Node check\".");
            }
            else if (template.Error is { Length: > 0 } error)
            {
                Console.Error.WriteLine($"Tried to write a settings file at {template.Path} and could not: {error}");
                Console.Error.WriteLine("Create it by hand there, or run the node from a folder you can write to.");
            }
            else
            {
                Console.Error.WriteLine($"Edit {template.Path}, then run \"Hospital.Node check\".");
            }
        }
        else
        {
            Console.Error.WriteLine(
                "Set them in the environment, or in a .env file beside the node, then run \"Hospital.Node check\".");
        }

        return 2;
    }

    // MOVED OFF A BUSY PORT, BUT ONLY WHEN THIS PROCESS IS GOING TO SERVE.
    // "install" must report the port the service will be given and "status" must
    // ask about the port it already has — neither may wander onto a free one.
    // Only "run" binds, so only "run" needs a port it can actually have.
    //
    // AFTER THE CONFIGURATION REPORT, NOT BEFORE IT. Resolving the bind has to
    // happen first, because a refusal to serve in clear text is one of the
    // problems printed above — but CHOOSING ANOTHER PORT logs "the port moved",
    // and a node that is about to refuse to start never uses the port it was
    // moved to. That line was the first thing an unconfigured node printed, and
    // it described something that did not happen.
    binding = verb is "run" ? resolved?.OnAFreePort(logger) : resolved;

    return await ServiceCommandLine.RunAsync(args, options, BuildComponents, logger).ConfigureAwait(false);
}
finally
{
    // AFTER THE HOST RETURNS, so the components' own stop records are written
    // before the sinks close. A logger disposed first swallows the shutdown.
    foreach (var resource in owned)
    {
        await resource.DisposeAsync().ConfigureAwait(false);
    }

    if (logger is IDisposable closeable)
    {
        closeable.Dispose();
    }

    // LAST, AND ONLY FOR A WINDOW THIS PROCESS OWNS. In the finally rather than
    // beside the configuration report, because every way out of this program
    // ends here — a refusal to start, a crash with a stack trace, and a serve
    // that stopped — and all three of them were invisible to somebody who
    // double-clicked the executable. See ConsoleWindow.
    ConsoleWindow.HoldOpen(args);
}

// ── Composition ─────────────────────────────────────────────────────────────
//
// A FACTORY, NOT A LIST. Everything below runs only for "run": built eagerly,
// "install" would open the database and bind the port of the service it is
// installing, and "status" would bind the ports of the service it is asking
// about.
IReadOnlyList<IHostedComponent> BuildComponents()
{
    var kernel = BuildKernel();
    var json = JsonFactory.From(kernel.Config);

    var pipeline = new HttpPipelineBuilder()
        .Use(new RoutingMiddleware(HospitalApi.Build(kernel.Actions, json)))
        .Build();

    // RESOLVED IN THE VERB, NOT HERE, so the certificate is not generated by
    // "install" or "status". It is non-null by this point: the run path refuses
    // to start without it.
    var bind = binding ?? throw new InvalidOperationException("The bind was not resolved before composition.");

    var transport = TransportFactory.Create(bind.Apply(new TransportOptions()), logger);

    IConnectionHandler handler = new Http1ConnectionHandler(pipeline, new HttpLimits(), logger);

    // TLS WRAPS THE HTTP HANDLER, so the handler never knows. That is what makes
    // the loopback and the LAN paths the same code with one decision in front of
    // them rather than two servers.
    if (bind.Tls is not null)
    {
        handler = TlsFactory.Wrap(handler, bind.Tls, logger);
    }
    else if (!bind.IsLoopback)
    {
        logger.Log(
            LogLevel.Warning,
            "hospital.serving_plaintext_on_network",
            new Dictionary<string, object?>(2)
            {
                ["bind"] = bind.EndPoint.ToString(),
                ["note"] = "HMS_HTTP_ALLOW_PLAINTEXT_LAN is set, so session tokens and patient "
                    + "records are being served unencrypted to this network.",
            });
    }

    var components = new List<IHostedComponent>
    {
        new TransportComponent("http", transport, handler, logger),
    };

    // NO TIMER WITHOUT A PEER, and no timer at interval 0. A loop that wakes every
    // five minutes to discover it has nowhere to dial is a log full of the same
    // line, which is how a real failure gets missed.
    if (settings.PeerConfigured && settings.SyncIntervalSeconds > 0)
    {
        components.Add(new SyncTimer(
            kernel.Actions,
            TimeSpan.FromSeconds(settings.SyncIntervalSeconds),
            logger));
    }

    Banner();

    return components;
}

Kernel BuildKernel()
{
    var (database, created) = LocalStore
        .OpenAsync(settings.DatabasePath, logger)
        .GetAwaiter()
        .GetResult();

    owned.Add(database);

    if (created)
    {
        logger.Log(
            LogLevel.Notice,
            "hospital.node_provisioned",
            new Dictionary<string, object?>(2)
            {
                ["database"] = settings.DatabasePath,
                ["note"] = "A new local database was created. It holds no patients until the "
                    + "first registration here or the first pull from the cloud.",
            });
    }

    return Kernel.Configure()
        .WithApplicationName("HospitalNode")
        .WithSettings(new EnvironmentSettingsSource())
        .WithPorts(ports => ports
            // ONE INSTANCE, NOT A FACTORY PER RESOLUTION. A transient database
            // adapter hands out a connection per resolution, so a transaction
            // opens on one and the writes run on others — and the rollback then
            // rolls back nothing. The adapter owns a single connection and gates
            // it; see SqliteDatabasePort.
            .Bind<IDatabasePort>(_ => database)
            .Bind<IClockPort>(_ => SystemClock.Instance)
            .Bind<ILoggerPort>(_ => logger)

            // THE PERMIT FACTORY, ONCE, FOR THE WHOLE PROCESS.
            //
            // All three modules enforce the same matrix, and each used to bind
            // its own copy with BindInternal. The kernel's ModuleContainer keeps
            // ONE owner per type, so the last module to register owned it and
            // the other two threw ScopeViolationException on their first
            // permission check — measured on sync.status, invisible to every
            // unit test, because a test builds the service by hand.
            //
            // It is stateless and reads one tiny local table per call, so it
            // belongs here rather than in any one module: app-lifetime, lazy,
            // and reachable from every scope through the core fallback. What is
            // never shared is a RESOLVED Permit, which belongs to one caller
            // for one action and is returned by value.
            .Bind<IPermits>(resolver => new Permits(
                new GrantStore(resolver.Make<IDatabasePort>(), resolver.Make<IClockPort>())))

            // THE PRINTERS, ONCE, FOR THE WHOLE PROCESS — and the reason this
            // node exists in the form it does.
            //
            // The cloud builds ESC/POS bytes it can never deliver: it is in
            // another country from the printer, so it hands the stream to a
            // browser, and a browser cannot open a socket. That is why PRN-5
            // ("printer offline: retry or save as PDF") and PRN-6 ("per-PC
            // default printer") are unimplemented on that side, and why
            // hms_print_log.printer was written as a hard-coded null here.
            //
            // This process runs on the hospital's own LAN. It opens the socket.
            //
            // STATELESS, SO IT IS A PORT AND NOT A MODULE'S BINDING. Six of the
            // modules still to be built print something — billing, pos, lab,
            // pharmacy, payers, inpatient — and a printer resolved per module
            // would repeat the Permits mistake exactly: one owner per type, and
            // a ScopeViolationException on whichever module registered second.
            .Bind<IPrinterPort>(resolver => new Printers(resolver.Make<ILoggerPort>())))
        .WithModules(
            typeof(ClinicalModule),
            typeof(SyncModule),
            typeof(AccessModule),
            typeof(ScreensModule))

        // ALL FOUR MODULES ARE ESSENTIAL, which for this node is not laziness.
        // The clinical module answers the queue screens, the screens module the
        // other eighty-odd, the sync module every tick, and the access module
        // every single request — the session guard runs in front of all of them.
        // There is no request here that needs none of the four, so an on-demand
        // graph would compute the same answer every call.
        .WithEssentialModules(
            typeof(ClinicalModule),
            typeof(SyncModule),
            typeof(AccessModule),
            typeof(ScreensModule))
        .Build();
}

void Banner()
{
    Console.WriteLine();
    Console.WriteLine($"  HKM Hospital node — {settings.BranchCode}");
    Console.WriteLine();
    Console.WriteLine($"    {"settings file",-21} {configuration.Summary}");

    foreach (var (label, value) in settings.Describe(binding))
    {
        Console.WriteLine($"    {label,-21} {value}");
    }

    ConfigurationNotes();

    if (binding is { IsSecure: true, Names.Count: > 0 })
    {
        Console.WriteLine();
        Console.WriteLine("    valid for             " + string.Join(", ", binding.Names));

        if (binding.Source.EndsWith("(generated, self-signed)", StringComparison.Ordinal))
        {
            // SAID ONCE, PLAINLY, TO THE PERSON INSTALLING IT. They are the one
            // who will be asked "why does it say not secure", and the answer
            // must not be a web search.
            Console.WriteLine(
                "    note                  self-signed: the first visit on each device shows a "
                + "warning. Accept it once, or install a certificate from the hospital's own CA.");
        }
    }

    Console.WriteLine();
    Console.WriteLine("  Ctrl+C to stop.");
    Console.WriteLine();
}

// ── What the settings file did ──────────────────────────────────────────────
//
// SEPARATE FROM THE BANNER'S TABLE because it is the diagnosis, not the state:
// a line here means somebody wrote something down that is not taking effect,
// and that is the fault this whole mechanism is most likely to produce.
void ConfigurationNotes()
{
    if (configuration.Directory is { } directory)
    {
        Console.WriteLine($"    {"read from",-21} {directory}");
    }

    if (configuration.Overridden.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine(
            "    note                  the environment already set these, so the file's values "
            + "were NOT used: " + string.Join(", ", configuration.Overridden));
    }

    foreach (var problem in configuration.Problems)
    {
        Console.WriteLine();
        Console.WriteLine("    ! " + problem);
    }
}

// ── The maintenance verbs ───────────────────────────────────────────────────
async Task<int> MaintainAsync(string which, string[] argv)
{
    Console.WriteLine();
    Console.WriteLine($"  HKM Hospital node — {settings.BranchCode}");
    Console.WriteLine($"    database              {settings.DatabasePath}");
    Console.WriteLine();

    if (!File.Exists(settings.DatabasePath))
    {
        // OPENING IT WOULD CREATE IT, schema and all, and then report a
        // perfectly healthy empty database — which is the one answer that would
        // convince somebody their data was gone.
        Console.Error.WriteLine("  ! There is no database at that path. Set HMS_DB_PATH, or check the spelling.");
        Console.WriteLine();

        return 2;
    }

    await using var store = new SqliteDatabasePort(settings.DatabasePath);

    if (which == "backup")
    {
        var path = argv.Length > 1 && argv[1].Length > 0 && argv[1][0] != '-'
            ? argv[1]
            : DefaultBackupPath();

        var result = await Maintenance.BackupAsync(store, path).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"  ! {result.Path}");
            Console.Error.WriteLine($"    {result.Problem}");
            Console.WriteLine();

            return 1;
        }

        Console.WriteLine($"    written               {result.Path}");
        Console.WriteLine($"    size                  {Maintenance.Readable(result.Bytes)}");
        Console.WriteLine();
        Console.WriteLine("    One file, consistent, with no -wal beside it: copy it off this machine.");
        Console.WriteLine();

        return 0;
    }

    if (which == "verify")
    {
        var result = await Maintenance.VerifyAsync(store).ConfigureAwait(false);

        Console.WriteLine($"    size                  {Maintenance.Readable(result.Bytes)}");
        Console.WriteLine($"    reclaimable           {Maintenance.Readable(result.ReclaimableBytes)}"
            + (result.ReclaimableBytes > 0 ? " — run \"compact\"" : ""));
        Console.WriteLine($"    file                  {(result.IsSound ? "sound" : "FAULTY")}");
        Console.WriteLine($"    references            {(result.Dangling.Count == 0
            ? "complete"
            : $"{result.Dangling.Count.ToString(CultureInfo.InvariantCulture)} incomplete")}");
        Console.WriteLine();

        foreach (var fault in result.Structural)
        {
            Console.Error.WriteLine("  ! " + fault);
        }

        if (result.Structural.Count > 0)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "    The FILE is damaged. Stop this node, take a copy of the database as it is, "
                + "and sync a known-good backup instead — a damaged file that is still being "
                + "written to gets worse.");
        }

        // A DANGLING REFERENCE IS REPORTED AND IS NOT A FAILURE. On a node that
        // pulls in batches, a visit whose patient row is in the next batch is
        // the NORMAL mid-sync state; exiting non-zero would make every health
        // probe red for the duration of a first download.
        foreach (var orphan in result.Dangling)
        {
            Console.WriteLine("    - " + orphan);
        }

        if (result.Dangling.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine(
                "    Incomplete references are usually a sync that has not finished. Run \"sync\" "
                + "until it reports no more, then verify again.");
        }

        Console.WriteLine();

        return result.IsSound ? 0 : 1;
    }

    var compacted = await Maintenance.CompactAsync(store).ConfigureAwait(false);

    if (!compacted.Succeeded)
    {
        Console.Error.WriteLine("  ! " + compacted.Problem);
        Console.WriteLine();

        return 1;
    }

    Console.WriteLine($"    before                {Maintenance.Readable(compacted.Before)}");
    Console.WriteLine($"    after                 {Maintenance.Readable(compacted.After)}");
    Console.WriteLine($"    reclaimed             {Maintenance.Readable(compacted.Reclaimed)}");
    Console.WriteLine();

    return 0;
}

/// <summary>Beside the database, stamped, so two runs on one day do not collide.</summary>
string DefaultBackupPath()
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(settings.DatabasePath))
        ?? Directory.GetCurrentDirectory();

    var stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);

    return Path.Combine(
        directory,
        $"hms-{LocalStore.Slug(settings.BranchCode)}-{stamp}.db");
}

// ── The two one-shot verbs ──────────────────────────────────────────────────
async Task<int> RunOnceAsync(string which)
{
    Console.WriteLine();
    Console.WriteLine($"  HKM Hospital node — {settings.BranchCode}");
    Console.WriteLine();
    Console.WriteLine($"    {"settings file",-21} {configuration.Summary}");

    foreach (var (label, value) in settings.Describe())
    {
        Console.WriteLine($"    {label,-21} {value}");
    }

    ConfigurationNotes();

    Console.WriteLine();

    var faults = new List<string>(configuration.Fatal);

    faults.AddRange(settings.Problems());

    if (faults.Count > 0)
    {
        foreach (var fault in faults)
        {
            Console.Error.WriteLine("  ! " + fault);
        }

        Console.WriteLine();

        return 2;
    }

    var actions = BuildKernel().Actions;

    if (which == "check")
    {
        var result = await actions.DispatchAsync("sync.status").ConfigureAwait(false);
        var status = result.Value<SyncStatus>();

        if (status is null)
        {
            Console.Error.WriteLine("  ! " + (result.Error?.Message ?? "sync.status did not answer."));
            Console.WriteLine();

            return 1;
        }

        Console.WriteLine($"    revision    {status.CurrentRev}");
        Console.WriteLine($"    pushed to   {status.PushedThrough}");
        Console.WriteLine($"    pulled to   {status.PulledThrough}");
        Console.WriteLine($"    waiting     {status.PendingRecords} row(s)");
        Console.WriteLine($"    last ok     {status.LastSuccessAt ?? "never"}");
        Console.WriteLine($"    last error  {status.LastError ?? "none"}");
        Console.WriteLine($"    stale       {(status.IsStale ? "YES — see above" : "no")}");
        Console.WriteLine();

        // NON-ZERO ON STALE, so this works as a monitoring check: a node that has
        // not synced for a day is a node somebody has to look at, and exiting 0
        // would hide it from every cron and every health probe.
        return status.IsStale ? 1 : 0;
    }

    if (!settings.PeerConfigured)
    {
        Console.Error.WriteLine("  ! No cloud is configured, so there is nothing to sync with.");
        Console.Error.WriteLine("    Set HMS_SYNC_PEER_URL and HMS_SYNC_KEY.");
        Console.WriteLine();

        return 2;
    }

    // sync.tick, NOT sync.now, AND THAT IS THE WHOLE POINT OF THE SPLIT.
    //
    // `sync.now` is the button on the admin screen: it is gated on
    // sync:all and reads the Identity of the person who pressed it. This
    // verb has no person behind it — it is typed at a terminal, or run by
    // Task Scheduler at 3am — so there is no Identity to present and
    // `Permit.Require` refuses it every single time. The verb was dead:
    // it printed "You do not have access to synchronisation on this node"
    // to an operator who IS the administrator.
    //
    // `sync.tick` is the same work with the gate deliberately left off,
    // which is safe for exactly one reason: nothing routes it
    // (RoutingTests pins that), so it is unreachable from the network and
    // only a process already running as this node can dispatch it. That
    // describes the timer and it describes this verb equally.
    var exchange = await actions.DispatchAsync("sync.tick").ConfigureAwait(false);
    var outcome = exchange.Value<SyncOutcome>();

    if (outcome is null)
    {
        Console.Error.WriteLine("  ! " + (exchange.Error?.Message ?? "sync.tick did not answer."));
        Console.WriteLine();

        return 1;
    }

    Console.WriteLine($"    pushed      {outcome.Pushed} row(s)");
    Console.WriteLine($"    pulled      {outcome.Pulled} row(s)");
    Console.WriteLine($"    more        {(outcome.HasMore ? "yes — run again" : "no")}");

    foreach (var error in outcome.Errors)
    {
        Console.Error.WriteLine("    ! " + error);
    }

    Console.WriteLine();

    return outcome.Succeeded ? 0 : 1;
}
