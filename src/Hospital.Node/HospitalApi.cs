using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hkm.Plugin.Http.Api.Contracts;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.HttpRouting.Api.Contracts;
using Hkm.Plugin.Json.Api.Contracts;
using Hospital.Access.Api.Contracts;
using Hospital.Access.Infrastructure.Controllers;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Infrastructure.Controllers;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Infrastructure.Controllers;
using Hospital.Sync.Infrastructure.Controllers;

namespace Hospital.Node;

/// <summary>
/// The node's local HTTP API: the same paths the cloud serves, answered offline.
/// </summary>
/// <remarks>
/// <para>
/// THE PATHS ARE THE CLOUD'S PATHS, UNDER <c>/api/hms</c>. That is not decoration
/// — it means a browser console written against the cloud works against this node
/// with one base URL changed, and a workstation does not need to know which of
/// the two it is talking to.
/// </para>
/// <para>
/// EVERY ROUTE NAMES ITS PAYLOAD TYPE, and that is the kernel's design rather
/// than a shortcoming of this file. <c>ExecuteStage.BindPayload</c> accepts a
/// payload the handler's parameter type is already an instance of and NOTHING
/// else: "an action takes a typed payload object, checked by the compiler".
/// Dispatching a <c>Dictionary</c> and expecting it to be bound — which is what
/// the PHP kernel's request objects would lead you to assume, and what the first
/// version of this file assumed — throws at dispatch, not at compile time. So
/// turning HTTP into a typed request is THIS layer's job, done once per route in
/// the <c>from</c> delegate below, where the compiler checks it.
/// </para>
/// <para>
/// WHY THE BRIDGE IS WRITTEN OUT HERE rather than taken from
/// <c>Hkm.Plugin.HttpActions</c>: that plugin maps a route to an action by
/// <c>RouteEntry</c> reference, which a host has to dig out of the compiled
/// table. For nine routes an explicit map is less code than the plumbing to get
/// those references, and the error mapping below is a thing this node wants to
/// own — the status codes it returns are the cloud's, and they are what a client
/// branches on.
/// </para>
/// <para>
/// EVERY ROUTE BUT THREE IS GUARDED, and the guard is a dispatch rather than a
/// direct call: it sends <c>access.resolve</c> through the same pipeline as
/// everything else, so the session lookup gets the same error handling, the same
/// correlation id and the same log line as the action it is protecting. The
/// resolved user then rides the dispatch as the kernel's <c>Identity</c>, which is
/// how <c>created_by</c> gets onto every row this node writes.
/// </para>
/// <para>
/// THE THREE UNGUARDED ONES ARE THE AUTH ROUTES THEMSELVES, and none of them is
/// a hole. <c>login</c> is where a credential is established, so it cannot require
/// one. <c>me</c> and <c>logout</c> carry the token AS THEIR PAYLOAD and are
/// answered by actions that refuse an unknown one — <c>me</c> with a 401,
/// <c>logout</c> by doing nothing. Guarding those two as well would resolve the
/// same token twice per call to answer the same question.
/// </para>
/// <para>
/// WHAT THE GUARD DOES NOT DO IS AUTHORISE. It establishes WHO is calling; it does
/// not check whether that person's role may use the endpoint. The cloud enforces a
/// per-module permission matrix on its own copies of these routes and this node
/// does not replicate it, so any signed-in member of staff can reach any route
/// here. That is a real gap and it is written down in the README rather than
/// implied by silence.
/// </para>
/// </remarks>
public static class HospitalApi
{
    /// <summary>The most a request body may be. A patient record is not large.</summary>
    private const long MaxBody = 256 * 1024;

    /// <summary>
    /// Set to <c>poll</c> by a client for a request it made on its own.
    /// </summary>
    /// <remarks>
    /// THE SAME HEADER THE CLOUD READS, spelled identically on purpose: the
    /// console in a browser talks to both, and a branch that invented its own
    /// name would have a timeout that worked in one place and not the other. See
    /// <c>SessionToken.Background</c> for what it changes and the cloud's
    /// <c>AuthenticateStage::ACTIVITY_HEADER</c> for the other half.
    /// </remarks>
    private const string ActivityHeader = "X-Hms-Activity";

    public static IRouteTable Build(ActionPipeline actions, IJsonCodec json)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(json);

        var routes = new RouteBuilder();

        // ── The console ───────────────────────────────────────────────────────
        //
        // FIRST, so the thing a person opens is the thing at the root. It serves
        // three embedded files and nothing else; see ConsoleUi for why they are
        // embedded and why they are the only unguarded routes besides auth.
        routes.AddConsole();

        // ── Signing in ────────────────────────────────────────────────────────
        //
        // THE ONLY ROUTE ON THIS NODE THAT NEEDS THE INTERNET. The password is
        // verified by the cloud, every time; there is no local credential check
        // to fall back to. See Hospital.Access.
        routes.Post(
            "/api/hms/auth/login",
            Dispatch<LoginRequest>(actions, json, "access.login", static (body, _) => body, guarded: false),
            name: "access.login");

        // THE TOKEN IS THE PAYLOAD, not a guard — see the class note.
        routes.Get(
            "/api/hms/auth/me",
            Dispatch<SessionToken>(actions, json, "access.resolve", FromBearer, guarded: false),
            name: "access.me");

        routes.Post(
            "/api/hms/auth/logout",
            Dispatch<SessionToken>(actions, json, "access.logout", FromBearer, guarded: false),
            name: "access.logout");

        // ── What this node is, and how its sync is doing ──────────────────────
        //
        // NEITHER TAKES A PAYLOAD, so neither needs a `from`. The controller
        // methods declare no payload parameter and a null payload binds.
        // WHO ELSE IS SIGNED IN HERE. Behind 'admin' in the matrix, because one
        // reception machine is used by three people a day and the previous
        // shift not signing out means the next person's work is filed under
        // somebody else's name.
        routes.Get(
            "/api/hms/auth/sessions",
            Dispatch(actions, json, "access.sessions"),
            name: "access.sessions");

        routes.Post(
            "/api/hms/auth/sessions/{id:uuid}/end",
            Dispatch<SessionReference>(
                actions,
                json,
                "access.session_end",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "access.session_end");

        // POLLED BY DECLARATION, both of them. The console asks for the sync chip
        // and the queue counts on a timer and for no other reason, so neither may
        // slide the idle window EVEN IF a client forgets the header — a forgotten
        // header would otherwise re-break the timeout silently, which is how this
        // was broken in the first place. Every other route slides unless its
        // caller says not to.
        routes.Get(
            "/api/hms/sync/status",
            Dispatch(actions, json, "sync.status", background: true),
            name: "sync.status");
        routes.Post("/api/hms/sync/now", Dispatch(actions, json, "sync.now"), name: "sync.now");

        // THE REFUSED ROWS. Not part of the status payload beyond their count,
        // because the payload is polled every twenty seconds by the console's
        // sync chip and a rejected row carries the whole row as JSON.
        routes.Get(
            "/api/hms/sync/rejects",
            Dispatch<RejectQuery>(
                actions,
                json,
                "sync.rejects",
                static (body, context) => body with { Limit = Number(Query(context, "limit"), body.Limit) }),
            name: "sync.rejects");

        routes.Post(
            "/api/hms/sync/rejects/{id:uuid}/clear",
            Dispatch<RejectReference>(
                actions,
                json,
                "sync.reject_clear",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "sync.reject_clear");

        // ── Patients ──────────────────────────────────────────────────────────
        routes.Post(
            "/api/hms/patients",
            Dispatch<RegisterPatientRequest>(actions, json, "patient.register", static (body, _) => body),
            name: "patient.register");

        routes.Get(
            "/api/hms/patients",
            Dispatch<PatientSearch>(
                actions,
                json,
                "patient.search",
                static (body, context) => body with
                {
                    Term = Query(context, "term") ?? Query(context, "q") ?? body.Term,
                    Limit = Number(Query(context, "limit"), body.Limit),
                }),
            name: "patient.search");

        routes.Get(
            "/api/hms/patients/{id:uuid}",
            Dispatch<PatientReference>(
                actions,
                json,
                "patient.get",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "patient.get");

        // PUT, AND THE ID COMES FROM THE PATH. Same verb and shape as the
        // cloud's PUT /api/hms/patients/{id}, so a client written against one
        // works against the other. The path wins over the body for the reason it
        // does on a move: the URL is what the caller asked for.
        routes.Put(
            "/api/hms/patients/{id:uuid}",
            Dispatch<UpdatePatientRequest>(
                actions,
                json,
                "patient.update",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "patient.update");

        // ── The console's screens ─────────────────────────────────────────────
        //
        // FIVE ROUTES FOR EIGHTY-EIGHT SCREENS. The screens differ in what they
        // declare, not in what they do, so one generic pair of routes reads them
        // all and one pair writes them. The alternative — a route per screen —
        // is some hundreds of routes, each one a place to forget the permission
        // check that this way happens exactly once, in ScreenService.
        //
        // The screen name is a path SEGMENT and is never built into SQL: it is
        // used to look up a declaration that ships inside the binary, and a name
        // that is not in it answers 404. See QueryBuilder for why that matters.
        routes.Get(
            "/api/hms/console/nav",
            Dispatch(actions, json, "screens.nav"),
            name: "screens.nav");

        routes.Get(
            "/api/hms/console/screens/{screen:segment}",
            Dispatch<ListQuery>(
                actions,
                json,
                "screens.list",
                static (body, context) =>
                {
                    body.Screen = context.RouteValue("screen") ?? body.Screen;
                    body.Q = Query(context, "q") ?? Query(context, "term");
                    body.Page = Number(Query(context, "page"), 1);
                    body.Size = Number(Query(context, "size"), 0);
                    // "true" IS WHAT THE CONSOLE SENDS. Reading only "1" meant
                    // the "Show cancelled and corrected records" box did nothing.
                    var voided = Query(context, "voided");
                    body.Voided = string.Equals(voided, "1", StringComparison.Ordinal)
                        || string.Equals(voided, "true", StringComparison.OrdinalIgnoreCase);
                    body.Date = Query(context, "date");
                    body.From = Query(context, "from");
                    body.To = Query(context, "to");

                    return body;
                }),
            name: "screens.list");

        routes.Get(
            "/api/hms/console/screens/{screen:segment}/{id:uuid}",
            Dispatch<DetailQuery>(
                actions,
                json,
                "screens.detail",
                static (body, context) =>
                {
                    body.Screen = context.RouteValue("screen") ?? body.Screen;
                    body.Id = context.RouteValue("id") ?? body.Id;

                    return body;
                }),
            name: "screens.detail");

        routes.Get(
            "/api/hms/console/forms/{action:segment}",
            Dispatch<FormRequest>(
                actions,
                json,
                "screens.form",
                static (body, context) =>
                {
                    body.Action = context.RouteValue("action") ?? body.Action;

                    // THE RECORD IS A QUERY PARAMETER, NOT PART OF THE PATH. The
                    // same action is opened both from a record and from a list,
                    // and a second route would be a second place to forget the
                    // permission check that sits behind this one.
                    body.Id = Query(context, "id");

                    return body;
                }),
            name: "screens.form");

        // THE PATH NAMES THE ACTION, THE BODY CARRIES THE FORM. One POST for
        // every write the console offers, because the action's own declaration
        // already says what it collects and what it may touch — and because a
        // write whose name is in the URL is a write that appears in a log.
        routes.Post(
            "/api/hms/console/actions/{action:segment}",
            Dispatch<WriteRequest>(
                actions,
                json,
                "screens.write",
                static (body, context) =>
                {
                    body.Action = context.RouteValue("action") ?? body.Action;

                    return body;
                }),
            name: "screens.write");

        // ── Visits and the queues ─────────────────────────────────────────────
        routes.Post(
            "/api/hms/visits",
            Dispatch<OpenVisitRequest>(actions, json, "visit.open", static (body, _) => body),
            name: "visit.open");

        // An EMPTY status asks for the counts — see VisitController.Queue. So the
        // two queue routes are one action, and the only difference is whether the
        // URL carried a queue name.
        routes.Get(
            "/api/hms/visits/queues",
            Dispatch<QueueRequest>(
                actions,
                json,
                "visit.queue",
                static (body, _) => body with { Status = "" },
                background: true),
            name: "visit.queues");

        // {queue:segment}, NOT {queue:alpha}. A status is `waiting_doctor`, and
        // `alpha` is letters only — so every queue but `registered` and `closed`
        // answered 404 while the console's own tiles linked to them. It was
        // invisible to the whole test suite, which exercises the service and
        // never the URL. `segment` is the right guard here because the value is
        // then CHECKED against VisitStatus by the controller; it never reaches a
        // filesystem, so `path`'s traversal guard is not the concern.
        routes.Get(
            "/api/hms/visits/queues/{queue:segment}",
            Dispatch<QueueRequest>(
                actions,
                json,
                "visit.queue",
                static (body, context) => body with
                {
                    Status = context.RouteValue("queue") ?? body.Status,
                    Limit = Number(Query(context, "limit"), body.Limit),
                    Offset = Number(Query(context, "offset"), body.Offset),
                }),
            name: "visit.queue");

        routes.Get(
            "/api/hms/visits/{id:uuid}/trail",
            Dispatch<VisitReference>(
                actions,
                json,
                "visit.trail",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "visit.trail");

        // ── Printing ──────────────────────────────────────────────────────────
        //
        // POST, NOT GET, for both. Each one records that a print happened and
        // decides whether it is a duplicate, so a prefetch, a refresh or a back
        // button on a GET would quietly issue copies — and the copy count is
        // exactly what PRN-4 relies on.
        routes.Post(
            "/api/hms/patients/{id:uuid}/card",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.card",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.card");

        routes.Post(
            "/api/hms/visits/{id:uuid}/slip",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.slip",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.slip");

        // ── THE FOUR A CASHIER'S SCREEN ISSUES ───────────────────────────
        //
        // Item 1 of the 20 December change requests: "Add one on the bill
        // screen for receipt, invoice, prescription and shift summary."
        //
        // EACH IS KEYED ON ITS OWN RECORD AND NOT ON THE BILL. A receipt
        // belongs to a PAYMENT — a part-paid bill has several, each its own
        // document with its own copy count — and a prescription and a shift
        // belong to neither. Hanging all four off `/bills/{id}` would have made
        // the second payment's receipt come out stamped DUPLICATE.
        routes.Post(
            "/api/hms/payments/{id:uuid}/receipt",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.receipt",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.receipt");

        routes.Post(
            "/api/hms/bills/{id:uuid}/invoice",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.invoice",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.invoice");

        routes.Post(
            "/api/hms/prescriptions/{id:uuid}/print",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.prescription",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.prescription");

        routes.Post(
            "/api/hms/shifts/{id:uuid}/summary",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.shift-summary",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.shift-summary");

        // The spool — PRN-5. A document whose printer was off is rendered,
        // logged and parked; these three are how it finally reaches paper or is
        // formally given up on.
        routes.Get(
            "/api/hms/print/waiting",
            Dispatch(actions, json, "print.waiting"),
            name: "print.waiting");

        routes.Post(
            "/api/hms/print/waiting/{id:uuid}/retry",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.retry",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.retry");

        routes.Post(
            "/api/hms/print/waiting/{id:uuid}/abandon",
            Dispatch<PrintReference>(
                actions,
                json,
                "print.abandon",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "print.abandon");

        // ── Printers ──────────────────────────────────────────────────────────
        //
        // UNDER /node/, NOT /hms/, AND THAT IS THE RIGHT SHELF. Everything under
        // /api/hms is the hospital's data and synchronises; a printer belongs to
        // this computer and never leaves it — see node-local.sql. Putting it
        // beside the patients would invite the first person adding a sync table
        // to assume it was one.
        routes.Get(
            "/api/node/printers",
            Dispatch(actions, json, "printer.list"),
            name: "printer.list");

        routes.Get(
            "/api/node/printers/options",
            Dispatch(actions, json, "printer.options"),
            name: "printer.options");

        routes.Post(
            "/api/node/printers",
            Dispatch<SavePrinterRequest>(actions, json, "printer.save", static (body, _) => body),
            name: "printer.save");

        routes.Post(
            "/api/node/printers/{id:uuid}/remove",
            Dispatch<PrinterReference>(
                actions,
                json,
                "printer.remove",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "printer.remove");

        routes.Post(
            "/api/node/printers/discover",
            Dispatch<TransportReference>(actions, json, "printer.discover", static (body, _) => body),
            name: "printer.discover");

        // A POST, because it puts paper out of a printer. Nothing that makes a
        // machine do something physical should be reachable by a prefetch.
        routes.Post(
            "/api/node/printers/{id:uuid}/test",
            Dispatch<PrinterReference>(
                actions,
                json,
                "printer.test",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "printer.test");

        // ── Triage ────────────────────────────────────────────────────────────
        //
        // UNDER THE VISIT, because a set of vitals has no meaning apart from
        // one: there is no "all the vitals" to list and no id a person would
        // ever type. The visit id in the path WINS over the body, for the same
        // reason it does on a move.
        routes.Post(
            "/api/hms/visits/{id:uuid}/vitals",
            Dispatch<RecordVitalsRequest>(
                actions,
                json,
                "triage.record",
                static (body, context) => body with { VisitId = context.RouteValue("id") ?? body.VisitId }),
            name: "triage.record");

        // UNDER THE VITALS ID, NOT THE VISIT'S. A visit has many sets and the
        // void names one of them; the cloud's own voids are shaped the same way
        // (POST /bills/{id}/void, POST /payments/{id}/void).
        routes.Post(
            "/api/hms/vitals/{id:uuid}/void",
            Dispatch<VoidVitalsRequest>(
                actions,
                json,
                "triage.void",
                static (body, context) => body with { Id = context.RouteValue("id") ?? body.Id }),
            name: "triage.void");

        routes.Get(
            "/api/hms/visits/{id:uuid}/vitals",
            Dispatch<VitalsHistoryRequest>(
                actions,
                json,
                "triage.history",
                static (body, context) => body with { VisitId = context.RouteValue("id") ?? body.VisitId }),
            name: "triage.history");

        routes.Post(
            "/api/hms/visits/{id:uuid}/status",
            Dispatch<MoveVisitRequest>(
                actions,
                json,
                "visit.move",

                // THE URL WINS OVER THE BODY for the visit id. The id is in the
                // path a client already committed to; a body disagreeing with it
                // is a mistake, and taking the body's would move a different
                // visit from the one the URL names.
                static (body, context) => body with { VisitId = context.RouteValue("id") ?? body.VisitId }),
            name: "visit.move");

        return routes.Build();
    }

    /// <summary>A route whose action takes no payload. Guarded.</summary>
    private static RouteHandler Dispatch(
        ActionPipeline actions,
        IJsonCodec json,
        string action,
        bool background = false) =>
        async context =>
        {
            var identity = await AuthenticateAsync(actions, context, background).ConfigureAwait(false);

            if (identity is null)
            {
                await WriteUnauthenticatedAsync(context, json).ConfigureAwait(false);

                return;
            }

            var result = await actions
                .DispatchAsync(action, payload: null, identity, context.RequestAborted)
                .ConfigureAwait(false);

            await RenderAsync(context, json, result).ConfigureAwait(false);
        };

    /// <summary>
    /// A route whose action takes a <typeparamref name="TRequest"/>.
    /// </summary>
    /// <param name="from">
    /// Folds the URL into the request the body supplied: route values and query
    /// parameters, applied with <c>with</c> so the compiler checks every name.
    /// A <c>GET /patients/{id}</c> has no body and the action still needs the id.
    /// </param>
    /// <param name="guarded">
    /// Resolve a session before dispatching, and refuse without one. False for
    /// the three auth routes only — see the class note.
    /// </param>
    /// <param name="background">
    /// A route that EXISTS to be polled, and so never slides the idle window
    /// whatever the caller says.
    /// </param>
    private static RouteHandler Dispatch<TRequest>(
        ActionPipeline actions,
        IJsonCodec json,
        string action,
        Func<TRequest, IHttpContext, TRequest> from,
        bool guarded = true,
        bool background = false)
        where TRequest : class, new() =>
        async context =>
        {
            Identity? identity = null;

            if (guarded)
            {
                identity = await AuthenticateAsync(actions, context, background).ConfigureAwait(false);

                if (identity is null)
                {
                    // BEFORE THE BODY IS READ. An unauthenticated caller must not
                    // be able to make this node parse a quarter-megabyte of JSON.
                    await WriteUnauthenticatedAsync(context, json).ConfigureAwait(false);

                    return;
                }
            }

            TRequest request;

            try
            {
                var body = context.Request.HasBody
                    ? await json
                        .ReadAsync<TRequest>(context.Request.Body, MaxBody, context.RequestAborted)
                        .ConfigureAwait(false)
                    : null;

                request = from(body ?? new TRequest(), context);
            }
            catch (JsonException e)
            {
                await WriteErrorAsync(
                    context,
                    json,
                    400,
                    "request.malformed",
                    "That request body is not valid JSON: " + e.Message).ConfigureAwait(false);

                return;
            }

            var result = await actions
                .DispatchAsync(action, request, identity, context.RequestAborted)
                .ConfigureAwait(false);

            await RenderAsync(context, json, result).ConfigureAwait(false);
        };

    /// <summary>
    /// Who is calling, or null when nobody has proved it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THROUGH THE PIPELINE, NOT AROUND IT. Resolving the token is a dispatch of
    /// <c>access.resolve</c>, so it is logged, correlated and error-handled like
    /// every other action rather than being a side channel the rest of the
    /// observability does not see.
    /// </para>
    /// <para>
    /// EVERY FAILURE IS THE SAME ANSWER: null. A malformed header, an unknown
    /// token, an expired session and a deactivated user are all "sign in again" to
    /// the caller, and telling them apart would say which tokens had once been
    /// real.
    /// </para>
    /// </remarks>
    private static async Task<Identity?> AuthenticateAsync(
        ActionPipeline actions,
        IHttpContext context,
        bool background)
    {
        if (BearerToken(context) is not { Length: > 0 } token)
        {
            return null;
        }

        var result = await actions
            .DispatchAsync(
                "access.resolve",
                new SessionToken { Token = token, Background = background || IsPoll(context) },
                identity: null,
                context.RequestAborted)
            .ConfigureAwait(false);

        if (!result.IsSuccess || result.Value<SignedInUser>() is not { } user || user.UserId.Length == 0)
        {
            return null;
        }

        return new Identity(
            user.UserId,

            // THE BRANCH IS THE TENANT on this node, which is what makes the
            // kernel's own tenant field the right place for it rather than a
            // custom claim: every row written here carries this branch id, and
            // the id travels with the identity that caused the write.
            tenantId: user.BranchId ?? "",
            roles: user.Roles,

            // NO PERMISSIONS ARE CARRIED, and that is honest rather than
            // restrictive: this node enforces no permission matrix (see the class
            // note), so a permission set here would be a list nothing consults.
            permissions: null,

            // The cloud is a remote identity provider as far as this node is
            // concerned — it holds the password and this node never sees one.
            credential: CredentialKind.Token,
            username: user.Username,
            fullName: user.FullName);
    }

    /// <summary>
    /// A <c>SessionToken</c> payload built from the Authorization header.
    /// </summary>
    /// <remarks>
    /// The body wins if it carried a token, so a client that cannot set headers
    /// still works; the header is the normal path.
    /// </remarks>
    private static SessionToken FromBearer(SessionToken body, IHttpContext context) =>
        (body.Token.Length > 0 ? body : body with { Token = BearerToken(context) ?? "" })
        with
        {
            // `GET /auth/me` IS BOTH THINGS. It is what "Stay signed in" presses,
            // which must slide the window — that is the whole point of the
            // button — and it is also what a client polling for its permissions
            // would call. The header is the only thing that can tell them apart,
            // so it is read here as well as in the guard.
            Background = body.Background || IsPoll(context),
        };

    /// <summary>Whether the client says it made this request on its own.</summary>
    private static bool IsPoll(IHttpContext context) =>
        string.Equals(
            context.Request.Headers[ActivityHeader]?.Trim(),
            "poll",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The bearer token on this request, if there is one.
    /// </summary>
    /// <remarks>
    /// THE SCHEME IS COMPARED CASE-INSENSITIVELY because RFC 7235 says it is
    /// case-insensitive, and clients write "bearer" as often as "Bearer".
    /// </remarks>
    private static string? BearerToken(IHttpContext context)
    {
        if (context.Request.Headers["Authorization"] is not { Length: > 0 } header)
        {
            return null;
        }

        const string Scheme = "Bearer ";

        return header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            ? header[Scheme.Length..].Trim()
            : null;
    }

    private static Task WriteUnauthenticatedAsync(IHttpContext context, IJsonCodec json) =>
        WriteErrorAsync(
            context,
            json,
            401,
            "access.session.invalid",
            "Sign in again — this session is not valid or has timed out.");

    private static string? Query(IHttpContext context, string key) =>
        context.Request.Query.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    private static int Number(string? text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : fallback;

    /// <summary>
    /// An action result as an HTTP response.
    /// </summary>
    /// <remarks>
    /// THE ERROR BODY IS THE CLOUD'S SHAPE — <c>{ "error": { code, message,
    /// requestId, fields? } }</c> — because a client that handles the cloud's
    /// errors must handle this node's without a second code path. The status
    /// codes match for the same reason.
    /// </remarks>
    private static async Task RenderAsync(IHttpContext context, IJsonCodec json, ActionResult result)
    {
        if (result.IsSuccess)
        {
            context.Response.StatusCode = result.Status switch
            {
                ActionStatus.Created => 201,
                ActionStatus.NoContent => 204,
                _ => 200,
            };

            if (result.Status == ActionStatus.NoContent)
            {
                context.Response.ContentLength = 0;
                await context.Response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);

                return;
            }

            var body = json.SerializeToUtf8(result.Payload);

            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength = body.Length;

            await context.Response.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
            await context.Response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);

            return;
        }

        var error = result.Error;

        await WriteErrorAsync(
            context,
            json,
            StatusFor(result.Status),
            error?.Code ?? "internal_error",
            error?.Message ?? "Something went wrong.",
            error?.Fields).ConfigureAwait(false);
    }

    private static int StatusFor(ActionStatus status) => status switch
    {
        ActionStatus.Unauthenticated => 401,
        ActionStatus.Forbidden => 403,
        ActionStatus.NotFound => 404,
        ActionStatus.Invalid => 422,
        ActionStatus.Conflict => 409,
        ActionStatus.Throttled => 429,

        // A cancelled action is the CLIENT having gone away, so 499 in spirit —
        // but 499 is nginx's invention, not HTTP's, and a proxy in between will
        // not know it. 503 is the honest standard answer: nothing was done, try
        // again.
        ActionStatus.Cancelled => 503,
        ActionStatus.Unavailable => 503,
        _ => 500,
    };

    private static async Task WriteErrorAsync(
        IHttpContext context,
        IJsonCodec json,
        int status,
        string code,
        string message,
        IReadOnlyDictionary<string, string>? fields = null)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";

        var body = json.SerializeToUtf8(new
        {
            error = new
            {
                code,
                message,
                requestId = context.CorrelationId,

                // Omitted when empty rather than sent as {}: a client testing for
                // the key is testing "was this a field-level failure".
                fields = fields is { Count: > 0 } ? fields : null,
            },
        });

        context.Response.ContentLength = body.Length;

        await context.Response.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        await context.Response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);
    }
}
