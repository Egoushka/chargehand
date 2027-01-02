namespace Chargehand.Onboarding;

/// <summary><c>chargehand setup-prompt [&lt;repository path&gt;] [--profile &lt;path&gt;]</c>: prints a markdown prompt a person can paste
/// into their own coding AI to set chargehand up for a repository. It needs no profile, makes no network call, and exits 0 after
/// printing, 2 on a usage error.</summary>
public static class SetupPromptCli
{
    public const string Usage = "usage: chargehand setup-prompt [<repository path>] [--profile <path>]";

    /// <param name="workingDirectory">Where a relative repository or profile path is resolved.</param>
    /// <param name="profilePath">The profile named by the global option or environment, or null for the per-user default.</param>
    public static int Run(IReadOnlyList<string> args, string workingDirectory, string? profilePath, TextWriter output, TextWriter error)
    {
        string? repository = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Count:
                    profilePath = args[++i];
                    break;
                case var positional when !positional.StartsWith("--", StringComparison.Ordinal) && repository is null:
                    repository = positional;
                    break;
                default:
                    error.WriteLine(Usage);
                    return 2;
            }
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository ?? ".", workingDirectory));
        if (!Directory.Exists(path))
        {
            error.WriteLine($"{path} is not a directory");
            return 2;
        }
        var profile = Path.GetFullPath(profilePath ?? DefaultProfilePath(), workingDirectory);
        output.WriteLine(Render(path, profile));
        return 0;
    }

    /// <summary>The markdown prompt printed for a repository and profile path.</summary>
    public static string Render(string repository, string profilePath) => $$"""
        # Set up chargehand for this repository

        You are helping a person set up chargehand for the repository `{{repository}}`.
        chargehand is a command-line tool that runs a coding agent on a pinned commit and returns an answer whose claims cite files and lines.

        Work in that repository and follow these steps in order.
        Do not claim a step passed unless you ran it and read its exit code.
        Do not print API keys, tokens or the contents of credential files.

        ## 1. Check the prerequisites

        - `dotnet --version` prints 10 or later.
        - `git --version` works.
        - One agent CLI is on `PATH`: `claude --version` or `opencode --version`.
        If the .NET SDK or git is missing, stop and ask the person to install it.
        If no agent CLI is installed, give the person the install and sign-in commands and wait for them before continuing.
        `chargehand doctor` checks the exact runtime version it supports.

        ## 2. Install chargehand

        If `chargehand --version` does not work, install it:

        ```bash
        dotnet tool install --global Chargehand
        export PATH="$PATH:$HOME/.dotnet/tools"
        ```

        If it is already installed, update it with `dotnet tool update --global Chargehand`.
        Confirm that `chargehand --version` prints a version.

        ## 3. Create a profile

        Use this profile path: `{{profilePath}}`.

        Run from the repository root:

        ```bash
        chargehand --profile "{{profilePath}}" init .
        ```

        If `init` says the profile exists, leave the existing file and continue.
        Pass `--force` only if the person asks you to replace it.
        The profile stores secret item names, never secret values.
        Keep the profile out of version control.

        ## 4. Check and fix the setup

        Run:

        ```bash
        chargehand --profile "{{profilePath}}" doctor
        ```

        Read each `ok`, `warn` and `fail` line and follow its `fix:`.
        If a check needs a sign-in or a credential, show the person the command or variable to set and wait.
        Never echo a credential.
        Continue only after `doctor` exits 0, or explain the remaining failure to the person.

        ## 5. Try one read-only request

        chargehand reads the commit you pin, not uncommitted changes.
        Run this in the repository:

        ```bash
        commit=$(git rev-parse HEAD)
        chargehand --profile "{{profilePath}}" run <<EOF
        {
          "contract_version": "request/v1",
          "text": "What does this repository do, and where does it start? Cite the files.",
          "context": {
            "interactive": false,
            "preset": "default",
            "repository": { "path": "{{repository}}", "commit": "$commit" }
          }
        }
        EOF
        ```

        Exit 0 means the run completed, 1 failed or was denied, 2 is a usage error and 3 needs input.
        Read the answer in `claims`; if `error` is present, read `error.action` and follow it.
        Do not edit repository files to make the request pass.

        ## 6. Connect chargehand to Claude Code (optional)

        If this agent is Claude Code and the person wants chargehand available in their sessions, add the stdio server:

        ```bash
        claude mcp add chargehand -e CHARGEHAND_PROFILE="{{profilePath}}" -- chargehand mcp
        ```

        For another client, use the snippets at https://github.com/Egoushka/chargehand/blob/main/docs/guide/clients.md.
        Do not change unrelated editor settings.

        ## Report back

        Tell the person:
        - the result of `chargehand --version`, `doctor` and the first request;
        - any step that needed their action (install, sign-in or a missing tool);
        - any error code and the command that produced it.

        If something still fails, run `chargehand --profile "{{profilePath}}" report` and give the person the file it writes.
        Read the file before sharing it.
        """;

    private static string DefaultProfilePath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable("HOME") ?? Directory.GetCurrentDirectory();
        return Path.Combine(home, ".config", "chargehand", "profile.json");
    }
}
