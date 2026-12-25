using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

public sealed class GitMirrorTests
{
    [Fact]
    public async Task A_remote_that_never_answers_ends_at_the_limit_as_unreachable()
    {
        using var dir = new TempDir();
        await GitRunner.RunAsync(dir.Path, ["init", "-q", "-b", "main"], CancellationToken.None);
        await GitRunner.RunAsync(dir.Path, ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "--allow-empty", "-m", "one"], CancellationToken.None);
        var mirror = new GitMirror("ext::sleep 120", new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "ext" }, TimeSpan.FromSeconds(1));

        var push = await mirror.PushAsync(dir.Path, "HEAD", "main", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Equal(PushState.Unreachable, push.State);
        Assert.Null(await mirror.FetchAsync(dir.Path, "main", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None));
    }
}
