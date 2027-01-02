using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Chargehand.Hosts.Runner;

/// <param name="Port">0 picks a free one.</param>
/// <param name="ApiKey">Required as a bearer token on every route.</param>
/// <param name="Listen">Loopback unless the runner sits on a private network; then <paramref name="AllowedHosts"/> must name it.</param>
/// <param name="Options">How the runner looks after the machine it runs on (ADR 0058); null: it does not.</param>
public sealed record RunnerSettings(int Port, string ApiKey, RunnerPolicy Policy, string Listen = "127.0.0.1", IReadOnlyList<string>? AllowedHosts = null, RunnerOptions? Options = null, string CgroupSlice = WalledSlice.Default, string CgroupRoot = "/sys/fs/cgroup");

/// <summary>What a runner on a laptop adds (ADR 0058).</summary>
/// <param name="KeepAwake">Hold the machine awake (<c>caffeinate</c>) while a session container runs. macOS only.</param>
/// <param name="Drain">When <c>GET /host</c> says <c>draining</c>.</param>
/// <param name="HostSource"><c>proc</c>: this machine's <c>/proc</c>; <c>engine</c>: ask the engine, for a machine whose engine is a virtual machine; <c>auto</c>: <c>proc</c> on Linux, <c>engine</c> elsewhere.</param>
public sealed record RunnerOptions(bool KeepAwake = false, DrainRules? Drain = null, string HostSource = "auto");

/// <summary>The runner (ADR 0039): the one process that holds the container engine's socket, in front of it a narrow HTTP API. Each route is one
/// engine call with its inputs checked by <see cref="RunnerPolicy"/> and <see cref="ContainerTemplate"/>; a caller names a run, a listed image
/// and numbers under ceilings, never a flag, a mount, a network mode or a capability. It touches only containers, volumes and networks that
/// carry chargehand's label or prefix, so it is safe on an engine that other stacks share.</summary>
public static partial class RunnerServer
{
    private const long MaxSeedBytes = 128L * 1024 * 1024;

    /// <param name="host">What <c>GET /host</c> reports; null: this machine's <c>/proc</c>. In a container that is the host's unless the engine hides it (lxcfs, a user namespace).</param>
    public static WebApplication Create(RunnerSettings settings, IContainerEngine engine, IHostSource? host = null)
    {
        var address = IPAddress.Parse(settings.Listen);
        IReadOnlyList<string> hosts = settings.AllowedHosts ?? [];
        if (!IPAddress.IsLoopback(address) && hosts.Count == 0)
            throw new InvalidOperationException($"the runner's listen address {settings.Listen} is not loopback; set allowed_hosts (ADR 0024)");
        var policy = settings.Policy;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(address, settings.Port);
            // derive: room for the runner's JSON requests; the bundle and seed-file routes raise it to their own limit.
            k.Limits.MaxRequestBodySize = 64 * 1024;
        });
        builder.Services.AddHostFiltering(o => o.AllowedHosts = ["localhost", "127.0.0.1", .. hosts]);
        var app = builder.Build();
        app.UseHostFiltering();
        var expected = Encoding.UTF8.GetBytes($"Bearer {settings.ApiKey}");
        app.Use(async (ctx, next) =>
        {
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString()), expected))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(ctx);
        });

        app.MapPost("/start", (HttpContext ctx, CancellationToken ct) => Guard(() => StartAsync(ctx, policy, engine, ct)));
        app.MapPost("/service", (HttpContext ctx, CancellationToken ct) => Guard(() => ServiceAsync(ctx, policy, engine, ct)));
        app.MapPost("/workspace", (HttpContext ctx, CancellationToken ct) => Guard(() => WorkspaceAsync(ctx, policy, engine, ct)));
        app.MapPost("/workspace/bundle", (HttpContext ctx, CancellationToken ct) => Guard(() => BundleWorkspaceAsync(ctx, policy, engine, ct)));
        app.MapPut("/out/{runId}/{name}", (HttpContext ctx, string runId, string name, CancellationToken ct) => Guard(() => PutOutAsync(ctx, runId, name, policy, engine, ct)));
        app.MapGet("/out/{runId}/{name}", (HttpContext ctx, string runId, string name, CancellationToken ct) => Guard(() => GetOutAsync(ctx, runId, name, policy, engine, ct)));
        app.MapPost("/signal", (HttpContext ctx, CancellationToken ct) => Guard(() => SignalAsync(ctx, engine, ct)));
        app.MapGet("/inspect/{id}", (HttpContext ctx, string id, CancellationToken ct) => Guard(() => InspectAsync(ctx, id, engine, ct)));
        app.MapGet("/logs/{id}", (HttpContext ctx, string id, CancellationToken ct) => Guard(() => LogsAsync(ctx, id, engine, ct)));
        app.MapPost("/remove/{id}", (HttpContext ctx, string id, CancellationToken ct) => Guard(() => RemoveAsync(ctx, id, engine, ct)));
        app.MapPost("/kill-all", (CancellationToken ct) => Guard(() => KillAllAsync(engine, ct)));
        app.MapGet("/host", (CancellationToken ct) => Guard(() => HostAsync(host, ct)));

        // The allowlist, so a server can preflight its session images before it admits a task; a route of its own, so a server older than it still reads /host.
        app.MapGet("/images", () => Ok(new RunnerImages([.. policy.Images]), RunnerJsonContext.Default.RunnerImages));

        app.MapGet("/count", (CancellationToken ct) => Guard(() => CountAsync(engine, ct)));
        app.MapGet("/resources", (CancellationToken ct) => Guard(() => ResourcesAsync(engine, ct)));
        app.MapPost("/volumes", (HttpContext ctx, CancellationToken ct) => Guard(() => CreateVolumeAsync(ctx, engine, ct)));
        app.MapDelete("/volumes/{name}", (string name, CancellationToken ct) => Guard(() => RemoveVolumeAsync(name, engine, ct)));
        app.MapPost("/networks", (HttpContext ctx, CancellationToken ct) => Guard(() => CreateNetworkAsync(ctx, engine, ct)));
        app.MapDelete("/networks/{name}", (string name, CancellationToken ct) => Guard(() => RemoveNetworkAsync(name, engine, ct)));
        app.MapPost("/egress", (HttpContext ctx, CancellationToken ct) => Guard(() => EgressAsync(ctx, policy, engine, ct)));
        app.MapPost("/connect", (HttpContext ctx, CancellationToken ct) => Guard(() => ConnectAsync(ctx, policy, engine, ct)));
        return app;
    }

    private static async Task<T> Body<T>(HttpContext ctx, JsonTypeInfo<T> info, CancellationToken ct) where T : class =>
        await ctx.Request.ReadFromJsonAsync(info, ct) ?? throw new JsonException("empty body");

    private static async Task<IResult> Guard(Func<Task<IResult>> handler)
    {
        try
        {
            return await handler();
        }
        catch (Exception e) when (e is JsonException or ArgumentException or BadHttpRequestException or InvalidOperationException)
        {
            return Reply(StatusCodes.Status400BadRequest, e.Message);
        }
        catch (ChargehandException e)
        {
            return Reply(StatusCodes.Status503ServiceUnavailable, e.Message);
        }
    }

    private static IResult Ok<T>(T body, JsonTypeInfo<T> info) => HttpResults.Json(body, info);

    private static IResult Refuse(string reason) => Reply(StatusCodes.Status403Forbidden, reason);

    private static IResult NotOurs() => Reply(StatusCodes.Status404NotFound, "no such session container");

    private static IResult Reply(int status, string error) => HttpResults.Json(new ErrorReply(error), RunnerJsonContext.Default.ErrorReply, statusCode: status);
}
