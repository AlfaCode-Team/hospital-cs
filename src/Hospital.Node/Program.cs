using System.Net;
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
using Hospital.Node.Setup;
using Hospital.Screens;
using Hospital.Screens.Application;
using Hospital.Sync;
using Hospital.Sync.Api.Contracts;

// ─────────────────────────────────────────────────────────────────────────────
// A hospital branch node: works offline, syncs when it can.
//
//   Hospital.Node               (or "run") serve, and sync on a timer
//   Hospital.Node setup         open the first-open setup screen in a browser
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

// The local database, once BuildKernel has opened it: the till timer needs it.
IDatabasePort? localDatabase = null;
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
    // ASKED FOR BY NAME, AT ANY TIME. The refuse-to-start path below opens this
    // screen by itself on a node that has never been configured; the verb is for
    // the OTHER occasion — a hospital that moved its cloud, or re-keyed a branch,
    // and would otherwise be editing a dotfile.
    if (verb is "setup")
    {
        return await RunSetupAsync("asked for").ConfigureAwait(false);
    }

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

        // ── THE FILE TO EDIT, NAMED ─────────────────────────────────────────
        //
        // STILL SAID, EVEN THOUGH THE SETUP SCREEN FOLLOWS. A node found like
        // this by an administrator on a terminal — over SSH, or because it was
        // running as a service — gets the path and the variable, which is what
        // that person wanted; the screen below is for the other person.
        if (configuration.Files.Count > 0)
        {
            // THE FILE IS FOUND AND STILL INCOMPLETE, which is the SECOND run:
            // the path is what makes that actionable, and it is not always where
            // the person expects — Load searches parent directories too.
            Console.Error.WriteLine($"Fill them in at {configuration.Files[^1]}, then run \"Hospital.Node check\".");
        }
        else if (!Environment.UserInteractive)
        {
            // ONLY WHERE NO SCREEN FOLLOWS. Saying "set them in the environment"
            // and then opening a form that sets them for you is two
            // instructions, and somebody would follow the harder one.
            Console.Error.WriteLine(
                "Set them in the environment, or in a .env file beside the node, then run \"Hospital.Node check\".");
        }

        // ── A FORM, NOT A REFUSAL, WHEN THERE IS SOMEBODY TO FILL IT IN ──────
        //
        // THE INSTRUCTION STAYS "OPEN http://127.0.0.1:8787". Everything above
        // still prints, because a terminal is where somebody who already knows
        // this node reads it — but the person who just ran an installer has a
        // console window they may not even see, no text editor open and no
        // reason to know a file beginning with a dot exists. Telling THEM to
        // edit a .env is telling them nothing, and the measured outcome is a
        // machine that looks installed and does nothing.
        //
        // NOT FOR A SERVICE. UserInteractive is false under the Windows service
        // manager and under launchd, where nobody is watching a screen and a
        // process that stayed up serving a form would report itself as running
        // while the branch did not exist. There the refusal — and the exit code
        // a service manager reads — is the correct behaviour, unchanged.
        if (verb is "run" && Environment.UserInteractive)
        {
            return await RunSetupAsync("this node is not configured yet").ConfigureAwait(false);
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

    // THE TILL CLOSER, ALWAYS. It needs only the local database, and a branch
    // that is offline is the one whose tills nobody upstairs is watching.
    if (localDatabase is not null && settings.BranchId.Length > 0)
    {
        var tillWork = new UnitOfWork(localDatabase, SystemClock.Instance, settings.BranchId);

        components.Add(new TillTimer(
            new TillKeeper(localDatabase, tillWork, new AuditTrail(localDatabase, tillWork, logger), settings.BranchId),
            TimeSpan.FromMinutes(1),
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
    localDatabase = database;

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

// ── The first-open setup screen ─────────────────────────────────────────────
//
// A WHOLE HOST OF ITS OWN, AND DELIBERATELY A SMALL ONE. No kernel, no modules
// and — the point — NO DATABASE. Opening the branch database here would create
// one, stamped with whatever branch id was in the environment, which on an
// unconfigured node is none: every row written into it afterwards would belong
// to a branch that does not exist. That is the exact fault the refuse-to-start
// path was written to prevent, and it is still prevented; what changes is that
// the person is handed a form instead of an exit code.
//
// LOOPBACK, ALWAYS, WHATEVER HMS_HTTP_BIND SAYS. This screen accepts a branch's
// sync key and an administrator's password, and it is unauthenticated because
// it is where the first credential COMES FROM. Serving that to a hospital
// network — in clear text, since no certificate is configured yet either —
// would hand both to anyone on the wifi. It is 127.0.0.1 or nothing.
async Task<int> RunSetupAsync(string because)
{
    var port = settings.HttpPort is > 0 and < 65536 ? settings.HttpPort : 8787;

    var bind = new NodeBinding
    {
        EndPoint = new IPEndPoint(IPAddress.Loopback, port),
        Source = "setup (loopback only)",
    }.OnAFreePort(logger);

    var file = configuration.Files.Count > 0
        ? configuration.Files[^1]
        : Path.Combine(Directory.GetCurrentDirectory(), ".env");

    // THE SAME LIST THE START PATH PRINTS, RECOMPUTED ON EVERY READ — because a
    // save changes the environment under it, and the screen's last question is
    // whether the node can start now.
    var setup = new SetupService(
        file,
        configuration.Overridden,
        () =>
        {
            var current = NodeSettings.FromEnvironment();
            var faults = new List<string>(configuration.Fatal);

            faults.AddRange(current.Problems());

            if (NodeBinding.Resolve(current).Problem is { } fault)
            {
                faults.Add(fault);
            }

            return faults;
        });

    var pipeline = new HttpPipelineBuilder()
        .Use(new RoutingMiddleware(SetupApi.Build(setup)))
        .Build();

    var transport = TransportFactory.Create(bind.Apply(new TransportOptions()), logger);

    await using var component = new TransportComponent(
        "setup",
        transport,
        new Http1ConnectionHandler(pipeline, new HttpLimits(), logger),
        logger);

    using var stopping = new CancellationTokenSource();

    Console.CancelKeyPress += (_, eventArgs) =>
    {
        // CANCEL THE DEFAULT, so the finally blocks run and the transport closes
        // its listener. Without this the process is killed where it stands and
        // the port is left in TIME_WAIT, so the very next start — which is the
        // start that matters, the one after saving — reports the port as busy.
        eventArgs.Cancel = true;
        stopping.Cancel();
    };

    await component.StartAsync(stopping.Token).ConfigureAwait(false);

    Console.WriteLine();
    Console.WriteLine("  HKM Hospital node — setup");
    Console.WriteLine();
    Console.WriteLine($"    why                   {because}");
    Console.WriteLine($"    settings file         {file}");
    Console.WriteLine($"    open                  {bind.Url}");
    Console.WriteLine();
    Console.WriteLine("  Open that address in a browser on THIS computer and fill in the form.");
    Console.WriteLine("  Nothing else is being served: no database is open and no patient record");
    Console.WriteLine("  can be read or written from here.");
    Console.WriteLine();
    Console.WriteLine("  Ctrl+C to stop.");
    Console.WriteLine();

    try
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, stopping.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C. The expected way out of this screen.
    }

    await component.StopAsync(CancellationToken.None).ConfigureAwait(false);

    Console.WriteLine();
    Console.WriteLine("  Setup closed. Start the node again to run as the branch.");
    Console.WriteLine();

    // ZERO, BECAUSE SETUP RAN AND ENDED. Whether the node is configured now is
    // answered by starting it, and the next start says so with its own banner —
    // reporting a failure code here would make a successful setup look like one.
    return 0;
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

        // ── A FILE TO EDIT, FOR THE PERSON WHO CANNOT OPEN A BROWSER ────────
        //
        // THIS IS THE VERB THAT SERVES THEM. "run" hands an unconfigured node to
        // a setup screen, which is right for somebody standing at a clinic PC
        // and useless over SSH on a headless box — and that is exactly who types
        // "check". So the template lands here instead, where it is asked for by
        // a person at a terminal rather than written by a service on every
        // failed start.
        if (configuration.Files.Count == 0)
        {
            var template = EnvFile.WriteTemplate();

            Console.WriteLine();

            if (template.Written)
            {
                Console.WriteLine($"  A settings file has been written for you: {template.Path}");
                Console.WriteLine("  Fill it in, or run \"Hospital.Node setup\" and use a browser.");
            }
            else if (template.Error is { Length: > 0 } error)
            {
                Console.WriteLine($"  Tried to write {template.Path} and could not: {error}");
            }
            else
            {
                Console.WriteLine($"  Edit {template.Path}, or run \"Hospital.Node setup\".");
            }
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
