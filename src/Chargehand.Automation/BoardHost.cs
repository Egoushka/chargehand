using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Chargehand.Automation;

/// <summary>The wheelhouse board daemon over HTTP (ADR 0102): every call is a POST of <c>{"op": ..., ...}</c> to <c>api/board/op</c> with the intake key as a bearer token. The key is read from its file at
/// each call and left out of every message.</summary>
public sealed class BoardHost(HttpClient http, Func<string> key) : IBoardHost
{
    private const string Path = "api/board/op";

    public async Task<IReadOnlyList<BoardItem>> ListAsync(string state, CancellationToken ct)
    {
        using var doc = await CallAsync("board_ls", w => w.WriteString("state", state), ct);
        return [.. doc.RootElement.GetProperty("items").EnumerateArray().Select(Item)];
    }

    public async Task<BoardItem> ShowAsync(string id, CancellationToken ct)
    {
        using var doc = await CallAsync("board_show", w => w.WriteString("id", id), ct);
        return Item(doc.RootElement.GetProperty("item"));
    }

    public async Task ClaimAsync(string id, CancellationToken ct) => (await CallAsync("board_claim", w => w.WriteString("id", id), ct)).Dispose();

    public async Task PostAsync(string id, string text, CancellationToken ct) =>
        (await CallAsync("board_post", w => { w.WriteString("id", id); w.WriteString("text", text); }, ct)).Dispose();

    public async Task ReviewAsync(string id, CancellationToken ct) =>
        (await CallAsync("board_state", w => { w.WriteString("id", id); w.WriteString("state", "review"); }, ct)).Dispose();

    private async Task<JsonDocument> CallAsync(string op, Action<Utf8JsonWriter> fields, CancellationToken ct)
    {
        string secret;
        try
        {
            secret = key().Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IntakeException($"the board's intake key could not be read ({e.GetType().Name})");
        }
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("op", op);
            fields(writer);
            writer.WriteEndObject();
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new ByteArrayContent(body.ToArray()) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new IntakeException($"the board did not answer {op}: {e.Message.Replace(secret, "[key]", StringComparison.Ordinal)}");
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(text);
                if (response.IsSuccessStatusCode && doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True && doc.RootElement.TryGetProperty("result", out var result))
                {
                    var kept = JsonDocument.Parse(result.GetRawText());
                    doc.Dispose();
                    return kept;
                }
                var message = doc.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                throw new IntakeException($"the board answered {(int)response.StatusCode} to {op}{(message is null ? "" : $": {message}")}", (int)response.StatusCode);
            }
            catch (JsonException)
            {
                throw new IntakeException($"the board answered {(int)response.StatusCode} to {op} with a body that is not JSON", (int)response.StatusCode);
            }
            finally
            {
                doc?.Dispose();
            }
        }
    }

    private static BoardItem Item(JsonElement e) => new(Text(e, "id") ?? "", Text(e, "kind") ?? "", Text(e, "title") ?? "", Text(e, "work"), Text(e, "state") ?? "", Text(e, "owner"),
        e.TryGetProperty("ask", out var ask) && ask.ValueKind == JsonValueKind.Object ? Text(ask, "text") ?? "" : "",
        Strings(e, "paths"),
        e.TryGetProperty("checks", out var checks) && checks.ValueKind == JsonValueKind.Array
            ? [.. checks.EnumerateArray().Where(c => Text(c, "run") is { Length: > 0 }).Select(c => new BoardCheck(Text(c, "label") ?? "", Text(c, "run")!))]
            : [],
        e.TryGetProperty("updatedAt", out var at) && at.ValueKind == JsonValueKind.Number ? at.GetInt64() : 0);

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
