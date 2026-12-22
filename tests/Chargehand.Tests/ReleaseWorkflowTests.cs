using System.Text.RegularExpressions;

namespace Chargehand.Tests;

/// <summary>ADR 0058: the release workflow publishes the session images for linux/amd64 and linux/arm64. The workflow cannot run here; these checks pin its shape so a later edit does not drop the arm64 images or
/// the approval they sit behind.</summary>
public sealed partial class ReleaseWorkflowTests
{
    private static readonly string[] Lines = File.ReadAllLines(Repo.Path(".github", "workflows", "release.yml"));

    /// <summary>The lines of one job under <c>jobs:</c> (the <c>on:</c> block above it has keys of the same shape).</summary>
    private static string[] Job(string name)
    {
        var start = Array.FindIndex(Lines, Array.IndexOf(Lines, "jobs:") + 1, l => l == $"  {name}:");
        Assert.True(start >= 0, $"no job {name}");
        var end = Array.FindIndex(Lines, start + 1, l => JobStart().IsMatch(l));
        return Lines[start..(end < 0 ? Lines.Length : end)];
    }

    [GeneratedRegex(@"^  [a-z][a-z0-9-]*:\s*$")]
    private static partial Regex JobStart();

    [Fact]
    public void The_arm64_job_runs_natively_on_an_arm_runner_after_the_release_job_without_asking_for_another_approval()
    {
        var job = Job("session-arm64");

        Assert.Contains("    needs: release", job);
        Assert.Contains(job, l => Regex.IsMatch(l, @"^    runs-on: ubuntu-.*-arm$"));
        Assert.DoesNotContain(job, l => l.StartsWith("    environment:", StringComparison.Ordinal));      // the release job's approval is the only one
        Assert.Contains("      packages: write", job);
        // Not emulated: no QEMU, no --platform flag on the build.
        Assert.DoesNotContain(job, l => l.Contains("qemu", StringComparison.OrdinalIgnoreCase) || l.Contains("--platform", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_session_image_tag_becomes_an_index_of_the_amd64_image_from_the_release_job_and_the_arm64_one_built_here()
    {
        var text = string.Join('\n', Job("session-arm64"));

        Assert.Contains("docker buildx imagetools create -t \"$SESSION_IMAGE:$VERSION\" \"$SESSION_AMD64\" \"$SESSION_ARM64\"", text);
        Assert.Contains("docker buildx imagetools create -t \"$SESSION_JDK_IMAGE:$VERSION\" \"$SESSION_JDK_AMD64\" \"$SESSION_JDK_ARM64\"", text);
        // The JDK image is built on the arm64 session image by digest, as the amd64 one is on its own.
        Assert.Contains("--build-arg \"BASE=$SESSION_ARM64\"", text);
        var release = string.Join('\n', Job("release"));
        Assert.Contains("session_amd64: ${{ steps.digests.outputs.session }}", release);
        Assert.Contains("session_jdk_amd64: ${{ steps.digests.outputs.session_jdk }}", release);
    }

    [Fact]
    public void The_server_image_tag_becomes_an_index_too_so_docker_pull_works_on_an_arm_machine()
    {
        var text = string.Join('\n', Job("session-arm64"));

        Assert.Contains("docker build --label \"org.opencontainers.image.source=https://github.com/$GITHUB_REPOSITORY\" -t \"$SERVER_IMAGE:$VERSION-arm64\" .", text);
        Assert.Contains("docker buildx imagetools create -t \"$SERVER_IMAGE:$VERSION\" \"$SERVER_AMD64\" \"$SERVER_ARM64\"", text);
        Assert.Contains("server_amd64: ${{ steps.digests.outputs.server }}", string.Join('\n', Job("release")));
        // The digest to pin is the index's, not the amd64 image's.
        Assert.Contains("\"$SERVER_IMAGE:$VERSION\"", text[text.IndexOf("Digests to pin", StringComparison.Ordinal)..]);
    }

    /// <summary>A tag pushed twice has two digests, and every deployment that pins by digest gets a pull request for each.</summary>
    [Fact]
    public void The_release_job_pushes_the_amd64_images_under_an_amd64_tag_and_only_the_index_gets_the_version_tag()
    {
        var release = Job("release");
        foreach (var name in new[] { "IMAGE", "SESSION_IMAGE", "SESSION_JDK_IMAGE", "SESSION_MISE_IMAGE" })
        {
            var line = Assert.Single(release, l => l.TrimStart().StartsWith($"echo \"{name}=ghcr.io/", StringComparison.Ordinal));
            Assert.Contains(":$version-amd64\"", line);
        }
        Assert.DoesNotContain(release, l => l.Contains(":$version\"", StringComparison.Ordinal) && l.Contains("ghcr.io/", StringComparison.Ordinal));
    }

    /// <summary>Docker stops a push with "unknown blob" when ghcr.io does not serve a layer it has just accepted, and does not retry it; v0.22.0 lost its arm64 images to that twice.</summary>
    [Fact]
    public void Every_registry_write_goes_through_the_bounded_retry()
    {
        var writes = Lines.Where(l => !l.TrimStart().StartsWith('#') && (l.Contains("docker push", StringComparison.Ordinal) || l.Contains("imagetools create", StringComparison.Ordinal))).ToArray();

        Assert.Equal(12, writes.Length);      // four images on each platform and four indexes
        Assert.All(writes, l => Assert.Matches(@"^\s*(- )?(run: )?scripts/registry-retry\.sh docker (push|buildx imagetools create) ", l));
        Assert.True(File.Exists(Repo.Path("scripts", "registry-retry.sh")));
    }

    [Fact]
    public void The_new_job_pins_its_actions_and_keeps_expressions_out_of_shell_commands()
    {
        var job = Job("session-arm64");
        var inRun = false;
        foreach (var line in job)
        {
            var indent = line.Length - line.TrimStart().Length;
            if (inRun && (line.Trim().Length == 0 || indent > 8))
            {
                Assert.DoesNotContain("${{", line);
                continue;
            }
            inRun = false;
            var run = Regex.Match(line, @"^\s*(- )?run:\s*(?<rest>.*)$");
            if (run.Success)
            {
                Assert.DoesNotContain("${{", run.Groups["rest"].Value);
                inRun = run.Groups["rest"].Value is "|" or "|-";
            }
            var uses = Regex.Match(line, @"uses:\s*(?<ref>\S+)");
            if (uses.Success)
                Assert.Matches(@"@[0-9a-f]{40}$", uses.Groups["ref"].Value);
        }
    }

    [Fact]
    public void The_mcp_registry_job_still_follows_the_release_job()
    {
        Assert.Contains("    needs: release", Job("mcp-registry"));
    }

    [Fact]
    public void A_version_tag_push_starts_it_and_the_owner_approves_only_on_request()
    {
        var on = Lines.TakeWhile(l => l != "jobs:").ToArray();
        Assert.Contains("    tags: ['v*']", on);      // a tag pushed by `ws release --tag`, not a published GitHub Release
        Assert.DoesNotContain("  release:", on);
        var gate = string.Join('\n', Job("gate"));
        Assert.Contains("*,needs-approval,*) environment=release ;;", gate);
        Assert.Contains("*) environment=release-auto ;;", gate);
        Assert.Contains("|| { labels=needs-approval;", gate);      // a failed lookup asks for the approval rather than skipping it
        var release = Job("release");
        Assert.Contains("    needs: gate", release);
        Assert.Contains("    environment: ${{ needs.gate.outputs.environment }}", release);
        Assert.DoesNotContain(release, l => l.Contains("gh release create", StringComparison.Ordinal));      // the github-release job makes the release
    }

    [Fact]
    public void The_github_release_of_the_tag_is_made_after_the_release_job_from_the_changelog_section()
    {
        var job = Job("github-release");

        Assert.Contains("    needs: release", job);
        Assert.Contains("      contents: write", job);
        Assert.Contains(job, l => l.Contains("scripts/release-notes.sh", StringComparison.Ordinal));
        Assert.Contains(job, l => l.Contains("gh release create \"$GITHUB_REF_NAME\" --verify-tag", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_dispatches_renovate_the_hosted_app_opens_the_pin_pull_request_itself()
    {
        Assert.Equal(-1, Array.FindIndex(Lines, Array.IndexOf(Lines, "jobs:") + 1, l => l == "  pin:"));
        Assert.DoesNotContain(Lines, l => l.Contains("renovate.yml", StringComparison.Ordinal) || l.Contains("RENOVATE_DISPATCH_TOKEN", StringComparison.Ordinal));
    }
}
