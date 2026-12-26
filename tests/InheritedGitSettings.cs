using System.Runtime.CompilerServices;

namespace Chargehand.TestEnvironment;

/// <summary>
/// An agent session hands git its identity and hooks through GIT_CONFIG_COUNT, which beats the config of the repositories the tests make.
/// The tests, and the git processes they start, run without it, so they pass or fail the same way in a session and in CI.
/// In its place they get no automatic maintenance, which is a second git start after each commit and adds nothing to a repository a test throws away.
/// </summary>
internal static class InheritedGitSettings
{
    [ModuleInitializer]
    internal static void Drop()
    {
        (string Key, string Value)[] settings = [("maintenance.auto", "false"), ("receive.autogc", "false")];
        for (var i = 0; i < settings.Length; i++)
        {
            Environment.SetEnvironmentVariable($"GIT_CONFIG_KEY_{i}", settings[i].Key);
            Environment.SetEnvironmentVariable($"GIT_CONFIG_VALUE_{i}", settings[i].Value);
        }
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", $"{settings.Length}");
    }
}
