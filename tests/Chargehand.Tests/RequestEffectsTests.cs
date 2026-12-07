using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;

namespace Chargehand.Tests;

/// <summary>The closed list of human-only effects, refused in admission (chargehand#1143).</summary>
public sealed class RequestEffectsTests
{
    private static RunRequest With(params string[] effects) =>
        Runs.DraftRequest() with { Origin = new RequestOrigin("kiwi", "p-1", effects) };

    private static async Task<HttpResponseMessage> Post(HttpClient http, RunRequest request)
    {
        var post = new HttpRequestMessage(HttpMethod.Post, "/v1/runs") { Content = JsonContent.Create(request, options: ContractJson.Options) };
        post.Headers.Add("Prefer", "wait=0");
        return await http.SendAsync(post);
    }

    [Theory]
    [InlineData("money")]
    [InlineData("message_to_others")]
    [InlineData("delete_without_backup")]
    [InlineData("force_push_default_branch")]
    public async Task Each_human_only_effect_is_refused_with_a_typed_code(string effect)
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply), accounts: [new AccountSettings("kiwi", MaxConcurrentRuns: 2, AllowServerCredential: true)]);
        using var http = s.As(s.Keys.Create("kiwi", null).Key);
        var res = await Post(http, With("open_pull_request", effect));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var error = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
        Assert.Equal("effect_not_allowed", error.GetProperty("code").GetString());
        Assert.Contains(effect, error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Other_effects_are_admitted()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply), accounts: [new AccountSettings("kiwi", MaxConcurrentRuns: 2, AllowServerCredential: true)]);
        using var http = s.As(s.Keys.Create("kiwi", null).Key);
        var res = await Post(http, With("open_pull_request"));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
    }

    [Fact]
    public async Task The_owner_is_refused_too()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        var res = await Post(s.Http, With("money"));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
