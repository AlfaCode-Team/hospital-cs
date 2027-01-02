using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Hkm.Plugin.Http.Api.Contracts;
using Hkm.Plugin.HttpRouting;
using Hkm.Plugin.HttpRouting.Api.Contracts;

namespace Hospital.Node.Setup;

/// <summary>
/// The five routes an unconfigured node answers, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// THIS TABLE IS NOT <see cref="HospitalApi"/> WITH A FLAG. A node in setup has
/// no database, no modules and no sessions, so there is no route here that
/// could read or write a patient record even if somebody asked for one — the
/// handlers simply do not exist. That is a stronger statement than a guard on
/// every clinical route, and it is the reason setup runs as its own table.
/// </para>
/// <para>
/// IT SERIALISES WITH <c>System.Text.Json</c> DIRECTLY rather than through the
/// kernel's <c>IJsonCodec</c>, because the codec is built from a kernel's
/// configuration repository and in setup there is no kernel to build one from.
/// The naming policy below is camelCase to match what the codec produces, so
/// the browser reads one shape from both screens.
/// </para>
/// </remarks>
public static class SetupApi
{
    /// <summary>A pasted settings file is the largest thing this screen accepts.</summary>
    private const long MaxBody = 128 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static IRouteTable Build(SetupService setup)
    {
        ArgumentNullException.ThrowIfNull(setup);

        var routes = new RouteBuilder();

        routes.AddSetup();

        routes.Get(
            "/setup/state",
            async context => await WriteAsync(context, 200, setup.State()).ConfigureAwait(false),
            name: "setup.state");

        // ── TEST THE CONNECTION ───────────────────────────────────────────────
        //
        // A BUTTON OF ITS OWN, BEFORE SAVING, because the two things it can
        // prove — the address answers, the key is this branch's — are fixed by
        // two different people, and finding out after a save means a restart
        // before anyone knows whether it was worth it.
        routes.Post(
            "/setup/probe",
            async context =>
            {
                var form = await ReadAsync(context).ConfigureAwait(false);

                if (form is null)
                {
                    return;
                }

                var probe = await setup
                    .ProbeAsync(form.PeerUrl, form.Key, context.RequestAborted)
                    .ConfigureAwait(false);

                await WriteAsync(context, 200, probe).ConfigureAwait(false);
            },
            name: "setup.probe");

        routes.Post(
            "/setup/branches",
            async context =>
            {
                var form = await ReadAsync(context).ConfigureAwait(false);

                if (form is null)
                {
                    return;
                }

                var list = await setup
                    .BranchesAsync(form.PeerUrl, form.Username, form.Password, context.RequestAborted)
                    .ConfigureAwait(false);

                await WriteAsync(context, 200, list).ConfigureAwait(false);
            },
            name: "setup.branches");

        routes.Post(
            "/setup/save",
            async context =>
            {
                var form = await ReadAsync(context).ConfigureAwait(false);

                if (form is null)
                {
                    return;
                }

                // ASYNC BECAUSE A BARE CLOUD ADDRESS (redsea.hms.local) IS COMPLETED
                // FIRST, by asking which of https and http answers.
                var saved = await setup.SaveAsync(form, context.RequestAborted).ConfigureAwait(false);

                // 200 EVEN WHEN NOTHING WAS WRITTEN. The answer carries the list
                // of problems and the screen prints them beside the fields; a
                // 422 would make the browser's own error handling compete with
                // the only error message that is any use here.
                await WriteAsync(context, 200, saved).ConfigureAwait(false);
            },
            name: "setup.save");

        return routes.Build();
    }

    /// <summary>The posted form, or null when it could not be read and the 400 is already sent.</summary>
    private static async Task<SetupForm?> ReadAsync(IHttpContext context)
    {
        if (!context.Request.HasBody)
        {
            return new SetupForm();
        }

        // REFUSED BEFORE IT IS PARSED. This surface is unauthenticated by
        // necessity — it is where the credential comes FROM — so the one thing
        // it must not do is parse whatever arrives.
        if (context.Request.ContentLength > MaxBody)
        {
            await WriteAsync(
                context,
                413,
                new { error = "request.too_large", message = "That form is too large to be a settings file." })
                .ConfigureAwait(false);

            return null;
        }

        try
        {
            var form = await JsonSerializer
                .DeserializeAsync<SetupForm>(
                    context.Request.Body,
                    Json,
                    context.RequestAborted)
                .ConfigureAwait(false);

            return form ?? new SetupForm();
        }
        catch (JsonException exception)
        {
            await WriteAsync(
                context,
                400,
                new { error = "request.malformed", message = "That form was not valid JSON: " + exception.Message })
                .ConfigureAwait(false);

            return null;
        }
    }

    private static async Task WriteAsync<T>(IHttpContext context, int status, T payload)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        var response = context.Response;

        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = body.Length;

        // THE SAME HEADERS THE CONSOLE'S OWN ASSETS CARRY. This screen handles a
        // branch key and an administrator's password, so it is the LAST surface
        // on this node that should be framed, sniffed or allowed to leak a
        // referrer.
        response.Headers.Set("X-Content-Type-Options", "nosniff");
        response.Headers.Set("Referrer-Policy", "no-referrer");
        response.Headers.Set("X-Frame-Options", "DENY");
        response.Headers.Set("Cache-Control", "no-store");

        await response.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        await response.CompleteAsync(context.RequestAborted).ConfigureAwait(false);
    }
}
