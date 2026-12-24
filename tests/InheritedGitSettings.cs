using System.Runtime.CompilerServices;

namespace Chargehand.TestEnvironment;

/// <summary>
/// An agent session hands git its identity and hooks through GIT_CONFIG_COUNT, which beats the config of the repositories the tests make.
/// The tests, and the git processes they start, run without it, so they pass or fail the same way in a session and in CI.
/// </summary>
internal static class InheritedGitSettings
{
    [ModuleInitializer]
    internal static void Drop() => Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", null);
}
