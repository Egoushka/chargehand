using System.Net;
using System.Text;
using System.Text.Json;
using Chargehand.Automation;

namespace Chargehand.Tests;

/// <summary>ADR 0102: the board host speaks the daemon's <c>api/board/op</c> and keeps the key out of messages.</summary>
public class BoardHostTests
{
    private sealed class Daemon(Func<string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<(string Auth, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Calls.Add((request.Headers.Authorization!.ToString(), body));
            Assert.Equal("/api/board/op", request.RequestUri!.AbsolutePath);
            return reply(body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static BoardHost Host(Daemon daemon) => new(new HttpClient(daemon) { BaseAddress = new Uri("https://board.example.test/") }, () => "secret-key\n");

    [Fact]
    public async Task List_reads_items_with_their_checks_paths_and_ask()
    {
        var daemon = new Daemon(_ => Json(HttpStatusCode.OK, """
            {"ok":true,"result":{"items":[{"id":"b-1","kind":"task","title":"T","work":"build","state":"inbox","owner":null,"ask":{"text":"words"},"paths":["personal/repo/**"],"checks":[{"label":"l","run":"make"},{"label":"none"}],"updatedAt":42}]}}
            """));
        var items = await Host(daemon).ListAsync("inbox", default);

        var item = Assert.Single(items);
        Assert.Equal(("b-1", "build", "words", 42L), (item.Id, item.Work, item.Ask, item.UpdatedAt));
        Assert.Equal(["personal/repo/**"], item.Paths);
        Assert.Equal(["make"], item.Checks.Select(c => c.Run));
        Assert.Equal("Bearer secret-key", daemon.Calls.Single().Auth);
        using var sent = JsonDocument.Parse(daemon.Calls.Single().Body);
        Assert.Equal(("board_ls", "inbox"), (sent.RootElement.GetProperty("op").GetString(), sent.RootElement.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task A_refusal_becomes_an_intake_exception_with_the_status_and_no_key()
    {
        var host = Host(new Daemon(_ => Json(HttpStatusCode.Conflict, """{"ok":false,"error":{"message":"lane overlap"}}""")));
        var e = await Assert.ThrowsAsync<IntakeException>(() => host.ClaimAsync("b-1", default));

        Assert.Equal(409, e.Status);
        Assert.Contains("lane overlap", e.Message);
        Assert.DoesNotContain("secret-key", e.Message);
    }

    [Fact]
    public async Task Post_and_review_send_their_ops()
    {
        var daemon = new Daemon(_ => Json(HttpStatusCode.OK, """{"ok":true,"result":{}}"""));
        var host = Host(daemon);
        await host.PostAsync("b-1", "hello", default);
        await host.ReviewAsync("b-1", default);

        Assert.Contains("\"board_post\"", daemon.Calls[0].Body);
        Assert.Contains("\"board_state\"", daemon.Calls[1].Body);
        Assert.Contains("\"review\"", daemon.Calls[1].Body);
    }
}
