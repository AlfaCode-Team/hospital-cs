using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Hkm.Plugin.Http.Api.Contracts;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.HttpRouting.Api.Contracts;

namespace Hospital.Node;

/// <summary>
/// The browser console this node serves to itself: five files, embedded.
/// </summary>
/// <remarks>
/// <para>
/// EMBEDDED IN THE ASSEMBLY RATHER THAN READ FROM DISK, which is the one
/// decision in this file worth arguing about. <c>Hkm.Plugin.StaticFiles</c> is
/// already referenced and would serve a <c>wwwroot</c> with caching, ranges and
/// pre-compression written and tested — but it needs a DIRECTORY to exist
/// beside the running executable, and that introduces a state this node should
/// not have: running, serving its API, and answering the console's address with
/// a 404. Somebody would then be debugging a blank page instead of reading an
/// error. Embedding makes the console part of the binary, so it cannot be half
/// deployed, and it follows what this project already does with the schema SQL
/// and every <c>module.json</c>.
/// </para>
/// <para>
/// THE ASSETS ARE NOT GUARDED, and that is not an oversight. These three files
/// ARE the sign-in screen, so requiring a session to fetch them would be a
/// circular lock. They contain no patient data and no configuration — every
/// fact the console shows, it fetches from a guarded API route with a token.
/// </para>
/// <para>
/// THE POLICY HEADERS ARE THE POINT OF SERVING IT OURSELVES. The console is
/// locked to this origin: no script, style, font, image or connection from
/// anywhere else, nothing framing it, and no referrer leaving it. A console for
/// a clinical system should not be able to reach the internet even if somebody
/// later pastes a CDN tag into it — this says so at the protocol level rather
/// than relying on nobody doing that.
/// </para>
/// </remarks>
public static class ConsoleUi
{
    /// <summary>
    /// What the console may do, stated to the browser.
    /// </summary>
    /// <remarks>
    /// <c>'self'</c> everywhere, with <c>data:</c> for images because the favicon
    /// is an inline SVG — which exists so that a browser's automatic
    /// <c>/favicon.ico</c> request never becomes a 404 in this node's log.
    /// <c>form-action 'none'</c> because every form here is submitted by script;
    /// if the script fails to load, a form must do nothing rather than navigate
    /// a password into a URL.
    /// </remarks>
    // internal, not private: ConsoleTests pins it. Widening it to public would
    // make a node's own content policy part of its API for no caller's benefit.
    internal const string Policy =
        "default-src 'self'; "
        + "script-src 'self'; "
        + "style-src 'self'; "
        + "img-src 'self' data:; "
        + "font-src 'self'; "
        + "connect-src 'self'; "
        + "base-uri 'none'; "
        + "form-action 'none'; "
        + "frame-ancestors 'none'";

    private static readonly FrozenDictionary<string, Asset> Assets = Load();

    /// <summary>Declare the console's routes on an existing builder.</summary>
    /// <remarks>
    /// <para>
    /// <c>/</c> IS THE CONSOLE, because the address somebody is given is the
    /// address they type, and "open http://127.0.0.1:8787" is the whole
    /// instruction. The two assets live under <c>/ui/</c> so they cannot ever
    /// collide with a future <c>/api</c> path.
    /// </para>
    /// <para>
    /// NO CATCH-ALL. Three literal routes mean there is no path parameter to
    /// sanitise and no traversal to reason about: a request for a file that is
    /// not one of these three does not reach a file lookup at all.
    /// </para>
    /// </remarks>
    public static RouteBuilder AddConsole(this RouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.Get("/", Serve("ui/index.html"), name: "ui.index");
        routes.Get("/ui/console.css", Serve("ui/console.css"), name: "ui.css");
        routes.Get("/ui/console.js", Serve("ui/console.js"), name: "ui.js");

        return routes;
    }

    /// <summary>Declare the FIRST-OPEN setup screen's routes instead of the console's.</summary>
    /// <remarks>
    /// <para>
    /// THE SAME ADDRESS, A DIFFERENT SCREEN. A node that has never been told
    /// which branch it is serves setup at <c>/</c>, because the instruction
    /// somebody is given — open http://127.0.0.1:8787 — has to be the same one
    /// before and after the node knows who it is. There is no second port to
    /// explain and no second thing to remember.
    /// </para>
    /// <para>
    /// IT SHARES THE CONSOLE'S STYLESHEET, so the first screen a hospital ever
    /// sees looks like every screen after it. The two differ in one file.
    /// </para>
    /// </remarks>
    public static RouteBuilder AddSetup(this RouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.Get("/", Serve("ui/setup.html"), name: "setup.index");
        routes.Get("/ui/console.css", Serve("ui/console.css"), name: "setup.css");
        routes.Get("/ui/setup.js", Serve("ui/setup.js"), name: "setup.js");

        return routes;
    }

    private static RouteHandler Serve(string name) =>
        async context =>
        {
            var asset = Assets[name];
            var response = context.Response;

            response.Headers.Set("X-Content-Type-Options", "nosniff");
            response.Headers.Set("Referrer-Policy", "no-referrer");
            response.Headers.Set("X-Frame-Options", "DENY");
            response.Headers.Set("Content-Security-Policy", Policy);
            response.Headers.Set("ETag", asset.ETag);

            // NO-CACHE MEANS "REVALIDATE", NOT "DO NOT STORE". The console changes
            // only when the binary does, so the browser keeps the bytes and asks
            // whether they are still current; the answer is a 304 costing no body.
            // A max-age here would instead serve a stale console after an upgrade,
            // which is the one caching mistake that is hard to diagnose from the
            // other side of a phone call.
            response.Headers.Set("Cache-Control", "no-cache");

            if (Matches(context.Request.Headers["If-None-Match"], asset.ETag))
            {
                response.StatusCode = 304;
                response.ContentLength = 0;
                await response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);

                return;
            }

            response.StatusCode = 200;
            response.ContentType = asset.ContentType;
            response.ContentLength = asset.Bytes.Length;

            await response.WriteAsync(asset.Bytes, context.RequestAborted).ConfigureAwait(false);
            await response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);
        };

    /// <summary>
    /// Does the client already hold this version?
    /// </summary>
    /// <remarks>
    /// A CONTAINS CHECK, DELIBERATELY. <c>If-None-Match</c> may carry a list, and
    /// a proxy is allowed to weaken a strong tag to <c>W/"..."</c>. Parsing the
    /// grammar properly would buy nothing here: a false match can only serve a
    /// 304 for bytes the client says it has, and these three files are the only
    /// things being compared.
    /// </remarks>
    private static bool Matches(string? header, string etag) =>
        header is { Length: > 0 } && header.Contains(etag, StringComparison.Ordinal);

    /// <summary>
    /// Read the three files out of the assembly, once.
    /// </summary>
    /// <remarks>
    /// A MISSING RESOURCE THROWS AT STARTUP. It can only mean the csproj stopped
    /// embedding a file, and the alternative — discovering it as a 404 when
    /// somebody opens the console — hides a build fault as a runtime one.
    /// </remarks>
    private static FrozenDictionary<string, Asset> Load()
    {
        var assembly = typeof(ConsoleUi).Assembly;

        var wanted = new (string Name, string ContentType)[]
        {
            ("ui/index.html", "text/html; charset=utf-8"),
            ("ui/console.css", "text/css; charset=utf-8"),
            ("ui/console.js", "text/javascript; charset=utf-8"),
            ("ui/setup.html", "text/html; charset=utf-8"),
            ("ui/setup.js", "text/javascript; charset=utf-8"),
        };

        var assets = new Dictionary<string, Asset>(wanted.Length, StringComparer.Ordinal);

        foreach (var (name, contentType) in wanted)
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException(
                    $"The console asset '{name}' is not embedded in {assembly.GetName().Name}. "
                    + "It is declared as an EmbeddedResource with a LogicalName in "
                    + "Hospital.Node.csproj; that declaration is missing or has been renamed.");

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);

            var bytes = buffer.ToArray();

            assets[name] = new Asset(
                contentType,
                bytes,

                // The content's own hash, so the tag changes exactly when the file
                // does — and matches across a restart, which an assembly-version
                // or start-time tag would not.
                '"' + Convert.ToHexStringLower(SHA256.HashData(bytes))[..16] + '"');
        }

        return assets.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed record Asset(string ContentType, byte[] Bytes, string ETag);
}
