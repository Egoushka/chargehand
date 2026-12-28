using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Chargehand.Modules.Landing.Api;

/// <summary>Serves a <see cref="LandingService"/> on a unix socket (see <see cref="LandingWire"/>). A <c>submit</c> connection stays open until the landing has
/// its verdict and gets exactly one reply line; if the client goes away the landing still finishes, and asking again with the same id returns the same verdict.
/// The socket file is private to its owner.</summary>
public sealed class LandingSocketServer(LandingService service, string socketPath)
{
    public async Task RunAsync(CancellationToken ct)
    {
        if (File.Exists(socketPath))
            File.Delete(socketPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(socketPath))!);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen();
        try
        {
            for (; ; )
            {
                var accepted = await listener.AcceptAsync(ct);
                _ = Task.Run(() => HandleAsync(accepted, ct), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private async Task HandleAsync(Socket socket, CancellationToken ct)
    {
        using var client = socket;
        using var stream = new NetworkStream(client);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        try
        {
            var line = await reader.ReadLineAsync(ct);
            var reply = line is null ? LandingWire.Error("empty request") : await ReplyAsync(line, ct);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"), ct);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The client went away; the landing, if any, carries on.
        }
    }

    private async Task<string> ReplyAsync(string line, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            return LandingWire.Prop(e, "op") switch
            {
                "ping" => LandingWire.Ok("pong"),
                "submit" => await SubmitAsync(e),
                "init" => await InitAsync(e, ct),
                "record" => Record(e),
                "cancel" => LandingWire.Ok(service.Cancel(LandingWire.Prop(e, "id"))),
                "hold" => LandingWire.Ok(service.Hold(LandingWire.Prop(e, "on") != "false").ToString(CultureInfo.InvariantCulture)),
                "queue" => LandingWire.Ok(string.Join('\n', service.Queue())),
                "report" => LandingWire.Ok(service.Report(LandingWire.Prop(e, "id")) ?? "no verdict yet"),
                _ => LandingWire.Error("unknown op"),
            };
        }
        catch (JsonException)
        {
            return LandingWire.Error("not JSON");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return LandingWire.Error(ex.Message);
        }
    }

    private async Task<string> SubmitAsync(JsonElement e)
    {
        var sub = LandingWire.ParseSubmit(e, out var error);
        return sub is null ? LandingWire.Error(error) : LandingWire.Result(await service.SubmitAsync(sub));
    }

    private async Task<string> InitAsync(JsonElement e, CancellationToken ct)
    {
        var branch = LandingWire.Prop(e, "branch");
        var remote = LandingWire.Prop(e, "remote");
        await service.InitRepoAsync(LandingWire.Prop(e, "repo"), remote.Length > 0 ? remote : null, branch.Length > 0 ? branch : "main", ct);
        return LandingWire.Ok();
    }

    /// <summary>A caller that already ran the checks on a tree (<c>ws test</c>) says so, and the service does not run them again.</summary>
    private string Record(JsonElement e)
    {
        if (!e.TryGetProperty("check", out var c))
            return LandingWire.Error("record needs a check");
        service.Verdicts.RecordCaller(LandingWire.Prop(e, "repo"), LandingWire.Prop(e, "tree"), new LandingCheck(LandingWire.Prop(c, "id"), LandingWire.Prop(c, "command")),
            e.TryGetProperty("passed", out var p) && p.ValueKind == JsonValueKind.True, []);
        return LandingWire.Ok();
    }
}
