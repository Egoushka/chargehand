using Chargehand.Modules.Runners.Api;
using Microsoft.AspNetCore.Http;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace Chargehand.Hosts.Runner;

public static partial class RunnerServer
{
    private static async Task<IResult> StartAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var start = await Body(ctx, RunnerJsonContext.Default.RunnerStart, ct);
        if (policy.RefuseStart(start) is { } refusal)
            return Refuse(refusal);
        if (await engine.CountAsync(ct) >= policy.MaxContainers)
            return Reply(StatusCodes.Status429TooManyRequests, $"{policy.MaxContainers} session containers exist already");
        var spec = new ContainerSpec(start.RunId, start.Image, start.WorkVolume, start.OutVolume, start.Network, start.Env, start.MemoryMb, start.Cpus, start.Pids, start.Command,
            Caches: start.Caches, Home: start.Home, Install: start.Install == true, CodexHome: start.CodexHome);
        _ = ContainerTemplate.RunArgs(spec, "/dev/null");
        _ = ContainerTemplate.EnvFileLines(spec.Env);
        return Ok(new IdReply(await engine.StartAsync(spec, ct)), RunnerJsonContext.Default.IdReply);
    }

    private static async Task<IResult> ServiceAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var service = await Body(ctx, RunnerJsonContext.Default.RunnerService, ct);
        if (engine is not IServiceEngine starter)
            return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot start services");
        if (policy.RefuseService(service) is { } refusal)
            return Refuse(refusal);
        if (await engine.CountAsync(ct) >= policy.MaxContainers)
            return Reply(StatusCodes.Status429TooManyRequests, $"{policy.MaxContainers} containers exist already");
        var spec = new ServiceSpec(service.BatchId, service.Name, service.Image, service.Network, service.Port, service.Env, service.Tmpfs, service.MemoryMb);
        _ = ContainerTemplate.ServiceArgs(spec, "/dev/null");
        return Ok(new IdReply(await starter.StartServiceAsync(spec, ct)), RunnerJsonContext.Default.IdReply);
    }

    private static async Task<IResult> WorkspaceAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var workspace = await Body(ctx, RunnerJsonContext.Default.RunnerWorkspace, ct);
        if (engine is not IWorkspaceEngine preparer)
            return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot prepare workspaces");
        if (policy.RefuseWorkspace(workspace) is { } refusal)
            return Refuse(refusal);
        var spec = new WorkspaceSpec(workspace.RunId, workspace.Image, workspace.SourcePath, workspace.WorkVolume, workspace.Branch, workspace.Commit);
        _ = ContainerTemplate.WorkspaceArgs(spec); // the runner validates every value itself, whatever its engine does
        await preparer.PrepareWorkspaceAsync(spec, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> BundleWorkspaceAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var workspace = await Body(ctx, RunnerJsonContext.Default.RunnerBundleWorkspace, ct);
        if (engine is not IBundleWorkspaceEngine preparer)
            return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot prepare workspaces from a bundle");
        if (policy.RefuseBundleWorkspace(workspace) is { } refusal)
            return Refuse(refusal);
        var spec = new BundleWorkspaceSpec(workspace.RunId, workspace.Image, RunnerPolicy.OutPrefix + workspace.RunId, workspace.WorkVolume, workspace.Branch, workspace.Commit);
        _ = ContainerTemplate.BundleWorkspaceArgs(spec); // the runner validates every value itself, whatever its engine does
        await preparer.PrepareBundleWorkspaceAsync(spec, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> PutOutAsync(HttpContext ctx, string runId, string name, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var image = ctx.Request.Query["image"].ToString();
        if (engine is not IOutVolumeEngine volumes)
            return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot write into an output volume");
        if (policy.RefuseOutFile(image, name, write: true) is { } refusal)
            return Refuse(refusal);
        var spec = new OutFileSpec(runId, image, RunnerPolicy.OutPrefix + runId, name);
        _ = ContainerTemplate.OutFileArgs(spec, write: true);
        // The repository's bundle (ADR 0058) is far larger than a seed: it says its length first, is checked against the runner's limit, and goes to the helper as it arrives.
        if (name == ContainerTemplate.SourceBundleFile)
        {
            if (ctx.Request.ContentLength is not { } length)
                return Reply(StatusCodes.Status411LengthRequired, "the bundle needs a Content-Length");
            if (policy.RefuseBundleSize(length) is { } tooLarge)
                return Reply(StatusCodes.Status413PayloadTooLarge, tooLarge);
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bundleLimit)
                bundleLimit.MaxRequestBodySize = policy.MaxBundleBytes;
            await volumes.WriteOutStreamAsync(spec, ctx.Request.Body, length, ct);
            return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
        }
        // A seed is a bundle, far over the 64 KiB the other calls get.
        if (name == ContainerTemplate.SeedFile && ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxSeedBytes;
        using var body = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(body, ct);
        await volumes.WriteOutFileAsync(spec, body.ToArray(), ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> GetOutAsync(HttpContext ctx, string runId, string name, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var image = ctx.Request.Query["image"].ToString();
        // A transcript is served as a tail and never whole (ADR 0059): a file of that kind without ?tail is refused, and so is ?tail on any other file.
        if (ctx.Request.Query.ContainsKey("tail") || ContainerTemplate.OutFilesTail.Contains(name, StringComparer.Ordinal))
        {
            if (!int.TryParse(ctx.Request.Query["tail"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes))
                return Refuse("the end of a transcript is read with ?tail=<bytes>");
            if (policy.RefuseOutTail(image, name, bytes) is { } tailRefusal)
                return Refuse(tailRefusal);
            if (engine is not IOutTailEngine tailer)
                return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot read the end of a file in an output volume");
            var tailSpec = new OutFileSpec(runId, image, RunnerPolicy.OutPrefix + runId, name);
            _ = ContainerTemplate.OutTailArgs(tailSpec, bytes);
            using var tail = new MemoryStream();
            return await tailer.ReadOutTailAsync(tailSpec, bytes, tail, ct)
                ? HttpResults.Bytes(tail.ToArray(), "application/octet-stream")
                : Reply(StatusCodes.Status404NotFound, $"no {name} in the output volume");
        }
        if (engine is not IOutVolumeEngine volumes)
            return Reply(StatusCodes.Status501NotImplemented, "this runner's engine cannot read an output volume");
        if (policy.RefuseOutFile(image, name, write: false) is { } refusal)
            return Refuse(refusal);
        var spec = new OutFileSpec(runId, image, RunnerPolicy.OutPrefix + runId, name);
        _ = ContainerTemplate.OutFileArgs(spec, write: false);
        // A bundle can be large: it goes through a temporary file that is deleted when the response ends, not through memory.
        var file = new FileStream(Path.GetTempFileName(), new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite, Options = FileOptions.DeleteOnClose });
        try
        {
            if (!await volumes.ReadOutFileAsync(spec, file, ct))
            {
                await file.DisposeAsync();
                return Reply(StatusCodes.Status404NotFound, $"no {name} in the output volume");
            }
            file.Position = 0;
            return HttpResults.Stream(file, "application/octet-stream");
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static async Task<IResult> SignalAsync(HttpContext ctx, IContainerEngine engine, CancellationToken ct)
    {
        var signal = await Body(ctx, RunnerJsonContext.Default.RunnerSignal, ct);
        if (!await engine.OwnsAsync(signal.Id, ct))
            return NotOurs();
        await engine.SignalAsync(signal.Id, signal.Signal, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> InspectAsync(HttpContext ctx, string id, IContainerEngine engine, CancellationToken ct)
    {
        if (!await engine.OwnsAsync(id, ct))
            return NotOurs();
        var state = await engine.InspectAsync(id, ct);
        return Ok(new RunnerInspect(state.Status.ToString().ToLowerInvariant(), state.ExitCode, state.OomKilled, state.MemoryPeakMb), RunnerJsonContext.Default.RunnerInspect);
    }

    private static async Task<IResult> LogsAsync(HttpContext ctx, string id, IContainerEngine engine, CancellationToken ct)
    {
        if (!await engine.OwnsAsync(id, ct))
            return NotOurs();
        var bytes = int.TryParse(ctx.Request.Query["bytes"], out var b) ? Math.Clamp(b, 1, 65_536) : 8192;
        return Ok(new LogsReply(await engine.LogsTailAsync(id, bytes, ct)), RunnerJsonContext.Default.LogsReply);
    }

    private static async Task<IResult> RemoveAsync(HttpContext ctx, string id, IContainerEngine engine, CancellationToken ct)
    {
        if (!await engine.OwnsAsync(id, ct))
            return NotOurs();
        await engine.RemoveAsync(id, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> KillAllAsync(IContainerEngine engine, CancellationToken ct)
    {
        await engine.KillAllAsync(ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> HostAsync(IHostSource? host, CancellationToken ct)
    {
        var snapshot = await (host ?? new HostProbe()).ReadAsync(ct) ?? new HostSnapshot(null, null, null, null, null, null);
        return Ok(snapshot, RunnerJsonContext.Default.HostSnapshot);
    }

    private static async Task<IResult> CountAsync(IContainerEngine engine, CancellationToken ct) =>
        Ok(new CountReply(await engine.CountAsync(ct)), RunnerJsonContext.Default.CountReply);

    private static async Task<IResult> ResourcesAsync(IContainerEngine engine, CancellationToken ct)
    {
        var listed = await engine.ListAsync(ct);
        return Ok(new RunnerResources([.. listed.Containers], [.. listed.Networks], [.. listed.Volumes]), RunnerJsonContext.Default.RunnerResources);
    }

    private static async Task<IResult> CreateVolumeAsync(HttpContext ctx, IContainerEngine engine, CancellationToken ct)
    {
        var volume = await Body(ctx, RunnerJsonContext.Default.RunnerVolume, ct);
        if (RunnerPolicy.RefuseVolume(volume.Name) is { } refusal)
            return Refuse(refusal);
        await engine.CreateVolumeAsync(volume.Name, volume.RunId, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> RemoveVolumeAsync(string name, IContainerEngine engine, CancellationToken ct)
    {
        if (RunnerPolicy.RefuseVolume(name) is { } refusal)
            return Refuse(refusal);
        await engine.RemoveVolumeAsync(name, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> CreateNetworkAsync(HttpContext ctx, IContainerEngine engine, CancellationToken ct)
    {
        var network = await Body(ctx, RunnerJsonContext.Default.RunnerNetwork, ct);
        if (RunnerPolicy.RefuseNetwork(network.Name) is { } refusal)
            return Refuse(refusal);
        await engine.CreateNetworkAsync(network.Name, network.BatchId, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> RemoveNetworkAsync(string name, IContainerEngine engine, CancellationToken ct)
    {
        if (RunnerPolicy.RefuseNetwork(name) is { } refusal)
            return Refuse(refusal);
        await engine.RemoveNetworkAsync(name, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }

    private static async Task<IResult> EgressAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var egress = await Body(ctx, RunnerJsonContext.Default.RunnerEgress, ct);
        if (RunnerPolicy.RefuseNetwork(egress.Network) is { } refusal)
            return Refuse(refusal);
        if (policy.RefuseForwards(egress.Forwards) is { } forwardRefusal)
            return Refuse(forwardRefusal);
        // The model endpoint forwards only to the model's own host: the runner, not its caller, decides where a credential may travel.
        if (egress.Gateway is { } g && g.Host != Chargehand.Modules.Gateway.Api.EgressCli.DefaultModelHost)
            return Refuse($"the model endpoint forwards to {Chargehand.Modules.Gateway.Api.EgressCli.DefaultModelHost} only");
        // The same for the fallback key (ADR 0088): only the host the runner's operator named, and it must be an acceptable one.
        if (egress.Gateway?.Fallback is { } fb && (policy.FallbackHost is not { } allowed || !string.Equals(fb.Host, allowed, StringComparison.OrdinalIgnoreCase)
            || new Chargehand.Modules.Gateway.Api.GatewayFallback("k", fb.Host, 1m, new Chargehand.Modules.Gateway.Api.FallbackPrice(0, 0, 0, 0), fb.BaseUrl).Endpoint(out _) is null))
            return Refuse("the model endpoint's fallback goes only to the host the runner was started with (--fallback-host)");
        var gateway = egress.Gateway is { } m ? new ModelGatewaySpec(m.Credential, m.TokenKey, m.Host, m.Port,
            m.Fallback is { } f ? new Chargehand.Modules.Gateway.Api.GatewayFallback(f.Credential, f.Host, f.AllowanceUsd, new Chargehand.Modules.Gateway.Api.FallbackPrice(f.InputPerMtok, f.OutputPerMtok, f.CacheReadPerMtok, f.CacheWritePerMtok), f.BaseUrl) : null,
            m.ContextPolicy) : null;
        return Ok(new IdReply(await engine.StartEgressAsync(new EgressSpec(egress.BatchId, policy.EgressImage, egress.Network, egress.Allow, Forwards: egress.Forwards, Gateway: gateway), ct)), RunnerJsonContext.Default.IdReply);
    }

    private static async Task<IResult> ConnectAsync(HttpContext ctx, RunnerPolicy policy, IContainerEngine engine, CancellationToken ct)
    {
        var connect = await Body(ctx, RunnerJsonContext.Default.RunnerConnect, ct);
        if (policy.RefuseConnect(connect.Network) is { } refusal)
            return Refuse(refusal);
        if (!await engine.OwnsAsync(connect.Container, ct))
            return NotOurs();
        await engine.ConnectNetworkAsync(connect.Container, connect.Network, ct);
        return Ok(new RunnerEmpty(), RunnerJsonContext.Default.RunnerEmpty);
    }
}
