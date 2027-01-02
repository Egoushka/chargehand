using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Runtimes.OpenCode.Core;

namespace Chargehand.Runtimes.OpenCode.Api;

/// <summary>An OpenCode error response: HTTP status plus the tagged error body (e.g. InstructionEntryValueTooLargeError).</summary>
public sealed class OpenCodeException(HttpStatusCode status, string? tag, string message)
    : ChargehandException(CodeOf(status, message), $"OpenCode {(int)status} {tag}: {message}", ActionOf(CodeOf(status, message), message))
{
    /// <summary>What to do when the gateway refuses a call over a spend budget (LiteLLM: "Budget has been exceeded!").</summary>
    public const string BudgetAction = "The model gateway refused the call over a spend budget: raise the gateway key's budget, or wait for its reset.";

    /// <summary>What to do when OpenCode's 502, 503 or 504 relays a provider or gateway it cannot reach (ADR 0022). A generate call
    /// (e.g. intake, <see cref="OpenCodeClient.GenerateAsync"/>) already retried a bounded number of times before raising this.</summary>
    public const string ProviderUnavailableAction = "The model provider behind OpenCode is unavailable: wait for it to recover and send the request again.";

    public HttpStatusCode Status { get; } = status;
    public string? Tag { get; } = tag;

    /// <summary>OpenCode relays a gateway's rate limit, and a provider it cannot reach, as a 503 ServiceUnavailableError.</summary>
    private static ErrorCode CodeOf(HttpStatusCode status, string message) =>
        status == HttpStatusCode.TooManyRequests || RateLimited(message) ? ErrorCode.RateLimited
        : status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout ? ErrorCode.ProviderUnavailable
        : ErrorCode.Internal;

    private static string? ActionOf(ErrorCode code, string message) =>
        message.Contains("budget", StringComparison.OrdinalIgnoreCase) ? BudgetAction
        : code == ErrorCode.ProviderUnavailable ? ProviderUnavailableAction
        : null;
}

/// <summary>Hand-written client for the adapter's operations (docs/opencode-adapter-ops.json).</summary>
public sealed class OpenCodeClient : IOpenCodeClient
{
    private readonly HttpClient _http;

    /// <param name="http">BaseAddress = the server URL; no timeout (wait long-polls; callers pass deadlines).</param>
    public OpenCodeClient(HttpClient http, string password)
    {
        _http = http;
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));
    }

    public async Task<string> VersionAsync(CancellationToken ct) =>
        (await SendRequiredAsync(HttpMethod.Get, "/api/info", null, ct)).GetProperty("version").GetString()!;

    public Task<SessionInfo> CreateSessionAsync(CreateSessionBody body, CancellationToken ct) =>
        DataAsync(HttpMethod.Post, "/api/session", Body(body, OpenCodeJsonContext.Default.CreateSessionBody), OpenCodeJsonContext.Default.SessionInfo, ct,
            body.Route is { } route ? new Dictionary<string, string> { ["x-route"] = route } : null);

    public Task<SessionInfo> GetSessionAsync(string sessionId, CancellationToken ct) =>
        DataAsync(HttpMethod.Get, $"/api/session/{sessionId}", null, OpenCodeJsonContext.Default.SessionInfo, ct);

    public Task PromptAsync(string sessionId, string text, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Post, $"/api/session/{sessionId}/prompt", Body(new PromptBody(text), OpenCodeJsonContext.Default.PromptBody), ct);

    public Task WaitAsync(string sessionId, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Post, $"/api/experimental/session/{sessionId}/wait", null, ct);

    public async Task<IReadOnlyList<JsonElement>> MessagesAsync(string sessionId, CancellationToken ct) =>
        [.. (await DataElementAsync(HttpMethod.Get, $"/api/session/{sessionId}/message", null, ct)).EnumerateArray()];

    public async Task<bool> InterruptAsync(string sessionId, CancellationToken ct) =>
        (await SendRequiredAsync(HttpMethod.Post, $"/api/session/{sessionId}/interrupt", null, ct)).GetProperty("interrupted").GetBoolean();

    public Task<SessionInfo> ForkAsync(string sessionId, string? beforeMessageId, CancellationToken ct) =>
        DataAsync(HttpMethod.Post, $"/api/session/{sessionId}/fork", Body(new ForkBody(beforeMessageId), OpenCodeJsonContext.Default.ForkBody), OpenCodeJsonContext.Default.SessionInfo, ct);

    public Task CompactAsync(string sessionId, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Post, $"/api/session/{sessionId}/compact", Body(new CompactBody("steer"), OpenCodeJsonContext.Default.CompactBody), ct);

    public async Task<IReadOnlyList<JsonElement>> PermissionsAsync(string sessionId, CancellationToken ct) =>
        [.. (await DataElementAsync(HttpMethod.Get, $"/api/session/{sessionId}/permission", null, ct)).EnumerateArray()];

    public Task ReplyPermissionAsync(string sessionId, string requestId, string decision, string? message, CancellationToken ct) =>
        decision is "once" or "reject"
            ? SendVoidAsync(HttpMethod.Post, $"/api/session/{sessionId}/permission/{requestId}/reply",
                Body(new ReplyBody(decision, message), OpenCodeJsonContext.Default.ReplyBody), ct)
            : throw new ArgumentException("only 'once' or 'reject' (ADR 0006)", nameof(decision));

    public async Task<IReadOnlyList<JsonElement>> DiffAsync(string sessionId, CancellationToken ct) =>
        [.. (await DataElementAsync(HttpMethod.Get, $"/api/session/{sessionId}/diff", null, ct)).EnumerateArray()];

    public Task PutInstructionAsync(string sessionId, string key, string value, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Put, $"/api/experimental/session/{sessionId}/instructions/entries/{Uri.EscapeDataString(key)}",
            Body(new ValueBody(value), OpenCodeJsonContext.Default.ValueBody), ct);

    public Task PutMcpServerAsync(string name, string directory, McpConfigBody config, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Put, McpPath(name, directory), Body(new ConfigBody(config), OpenCodeJsonContext.Default.ConfigBody), ct);

    public Task RemoveMcpServerAsync(string name, string directory, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Delete, McpPath(name, directory), null, ct);

    public async Task<IReadOnlyList<McpServerStatus>> McpServersAsync(string directory, CancellationToken ct) =>
        [.. (await SendRequiredAsync(HttpMethod.Get, $"/api/mcp?{Location(directory)}", null, ct)).GetProperty("data").EnumerateArray().Select(s =>
        {
            var status = s.GetProperty("status");
            return new McpServerStatus(s.GetProperty("name").GetString()!, status.GetProperty("status").GetString()!,
                status.TryGetProperty("error", out var e) ? e.GetString() : null);
        })];

    /// <summary>A location is a deepObject query parameter; the spike found it, and the header form, work for these routes (O2).</summary>
    private static string Location(string directory) => $"location%5Bdirectory%5D={Uri.EscapeDataString(directory)}";

    private static string McpPath(string name, string directory) => $"/api/experimental/mcp/{Uri.EscapeDataString(name)}?{Location(directory)}";

    public Task MoveAsync(string sessionId, string directory, CancellationToken ct) =>
        SendVoidAsync(HttpMethod.Post, $"/api/session/{sessionId}/move", Body(new DirectoryBody(directory), OpenCodeJsonContext.Default.DirectoryBody), ct);

    /// <summary>
    /// Stateless, so safe to repeat: a bounded number of retries when OpenCode relays a provider failure (502, 503 or 504; the
    /// masking proxy's or a dropped gateway connection, ADR 0011), so a short outage does not cost the whole run. Session prompts
    /// are not repeated this way; a second submit would run the turn twice.
    /// </summary>
    public async Task<string> GenerateAsync(string? providerId, string? modelId, string prompt, CancellationToken ct)
    {
        var model = providerId is null ? null : new ModelBody(providerId, modelId!);
        for (var attempt = 1; ; attempt++)
            try
            {
                var root = await SendRequiredAsync(HttpMethod.Post, "/api/experimental/generate",
                    Body(new GenerateBody(prompt, model), OpenCodeJsonContext.Default.GenerateBody), ct);
                return GetData(root).GetProperty("text").GetString()!;
            }
            catch (OpenCodeException e) when (attempt < GenerateRetryAttempts && e.Code == ErrorCode.ProviderUnavailable)
            {
                await Task.Delay(GenerateRetryDelay, ct);
            }
    }

    internal static int GenerateRetryAttempts { get; set; } = 3;

    internal static TimeSpan GenerateRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    public async IAsyncEnumerable<JsonElement> EventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/event");
        using var res = await TransportAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureOk(res, ct);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(ct));
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line.StartsWith("data:", StringComparison.Ordinal))
                yield return JsonDocument.Parse(line.AsMemory(5)).RootElement.Clone();
    }

    private async Task<T> DataAsync<T>(HttpMethod method, string path, byte[]? body, JsonTypeInfo<T> info, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null) =>
        GetData(await SendRequiredAsync(method, path, body, ct, headers)).Deserialize(info)!;

    private async Task<JsonElement> DataElementAsync(HttpMethod method, string path, byte[]? body, CancellationToken ct) =>
        GetData(await SendRequiredAsync(method, path, body, ct));

    private static JsonElement GetData(JsonElement root) => root.GetProperty("data");

    private static byte[] Body<T>(T value, JsonTypeInfo<T> info) => JsonSerializer.SerializeToUtf8Bytes(value, info);

    private static ByteArrayContent JsonBody(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        return content;
    }

    private async Task SendVoidAsync(HttpMethod method, string path, byte[]? body, CancellationToken ct) =>
        await SendAsync(method, path, body, ct);

    private async Task<JsonElement> SendRequiredAsync(HttpMethod method, string path, byte[]? body, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null) =>
        await SendAsync(method, path, body, ct, headers) ?? throw new JsonException("OpenCode returned no body");

    /// <summary>
    /// The first request to a location that is still booting sees no providers and fails with
    /// 400 "Model unavailable" about a second before they load (observed on 2.0.16); that one case is retried.
    /// </summary>
    private async Task<JsonElement?> SendAsync(HttpMethod method, string path, byte[]? body, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, path);
            if (body is not null)
                req.Content = JsonBody(body);
            if (headers is not null)
                foreach (var (k, v) in headers)
                    req.Headers.TryAddWithoutValidation(k, v);
            using var res = await TransportAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            try
            {
                await EnsureOk(res, ct);
            }
            catch (OpenCodeException e) when (attempt < ModelBootAttempts && e.Status == HttpStatusCode.BadRequest && e.Message.Contains("Model unavailable", StringComparison.Ordinal))
            {
                await Task.Delay(ModelBootDelay, ct);
                continue;
            }
            if (res.StatusCode == HttpStatusCode.NoContent)
                return null;
            var text = await res.Content.ReadAsStringAsync(ct);
            if (text.Length == 0)
                return null;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
    }

    /// <summary>A refused connection means no OpenCode server listens at the URL: the action says how to start one.</summary>
    private async Task<HttpResponseMessage> TransportAsync(HttpRequestMessage req, HttpCompletionOption completion, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(req, completion, ct);
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError)
        {
            throw new ChargehandException(ErrorCode.RuntimeUnavailable, $"the OpenCode server at {_http.BaseAddress} is not reachable: {e.Message}",
                $"Start it: scripts/opencode-serve.sh <binary> <config> {_http.BaseAddress?.Port}");
        }
    }

    internal static int ModelBootAttempts { get; set; } = 10;

    internal static TimeSpan ModelBootDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    private static async Task EnsureOk(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode)
            return;
        var text = await res.Content.ReadAsStringAsync(ct);
        string? tag = null, message = text;
        try
        {
            var e = JsonDocument.Parse(text).RootElement;
            tag = e.TryGetProperty("_tag", out var t) ? t.GetString() : e.TryGetProperty("name", out var n) ? n.GetString() : null;
            message = e.TryGetProperty("message", out var m) ? m.GetString() : text;
        }
        catch (JsonException)
        {
            // An error body that is not JSON (e.g. a proxy HTML page) is still reported by status and raw text.
        }
        throw new OpenCodeException(res.StatusCode, tag, message ?? "");
    }
}
