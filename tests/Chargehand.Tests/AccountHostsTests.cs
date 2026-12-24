using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;

namespace Chargehand.Tests;

/// <summary>An account's allowed_hosts (chargehand#1141): a request naming a host outside the list is refused before a run starts.</summary>
public sealed class AccountHostsTests
{
    [Theory]
    [InlineData("gh:Egoushka/kiwi", "github.com")]
    [InlineData("https://GitLab.example.com/a/b.git", "gitlab.example.com")]
    [InlineData("git@Evil.example.com:a/b.git", "evil.example.com")]
    [InlineData("/srv/a@b:c/app", null)]
    [InlineData("/srv/chargehand/repos/app", null)]
    public void A_repository_path_names_its_host(string path, string? host) => Assert.Equal(host, AccountPolicy.HostOf(path));

    [Fact]
    public void An_account_with_a_bad_host_is_invalid() =>
        Assert.Contains(AccountSettings.Problems([new("kiwi", AllowedHosts: ["Git Hub"])]), p => p.Contains("allowed_hosts"));

    [Fact]
    public void The_field_reads_from_json() =>
        Assert.Equal(["github.com"], JsonSerializer.Deserialize("""[{"name":"kiwi","allowed_hosts":["github.com"]}]""", AccountsSettingsJsonContext.Default.IReadOnlyListAccountSettings)![0].AllowedHosts);

    [Theory]
    [InlineData("https://gitlab.example.com/a/b.git", HttpStatusCode.Forbidden)]
    [InlineData("/srv/repo", HttpStatusCode.Accepted)]
    public async Task A_request_naming_another_host_is_refused(string path, HttpStatusCode expected)
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply), accounts: [new AccountSettings("kiwi", AllowServerCredential: true, AllowedHosts: ["github.com"])]);
        using var http = s.As(s.Keys.Create("kiwi", null).Key);
        var request = Runs.DraftRequest() with { Context = new RequestContext(false, "draft", Repository: new RepositoryRef(path, "abc1234")) };
        var post = new HttpRequestMessage(HttpMethod.Post, "/v1/runs") { Content = JsonContent.Create(request, options: ContractJson.Options) };
        post.Headers.Add("Prefer", "wait=0");
        var res = await http.SendAsync(post);
        Assert.Equal(expected, res.StatusCode);
        if (expected == HttpStatusCode.Forbidden)
            Assert.Equal("host_not_allowed", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());
    }
}
