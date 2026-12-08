using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Config;

/// <summary>ADR 0109: a <c>codex.home</c> the container template would refuse is refused when the profile loads, not later as an exception from the template.</summary>
internal static class CodexHomeCheck
{
    public static void Validate(CodexSettings? codex)
    {
        if (codex?.Home is { } home && !ContainerTemplate.IsCodexHomePath(home))
            throw new ChargehandException(ErrorCode.InvalidRequest, $"codex.home '{home}' must be a plain absolute path (no .., colon, comma or whitespace)",
                "Set codex.home to the absolute directory of a `codex login`, for example /var/lib/chargehand/codex-home.");
    }
}
