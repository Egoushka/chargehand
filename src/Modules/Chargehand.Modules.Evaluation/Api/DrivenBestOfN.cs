using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Evaluation.Api;

/// <summary><c>driven.best_of_n</c> (docs/specs/2026-11-30-best-of-n.md): the deployment's switch for best-of-N. With the block left out the runner is the plain one and a task's <c>best_of_n</c> flag is ignored;
/// with it, a task that sets the flag runs as attempts on the free models. The model lists come from the owner's policy and are never listed in this repository.</summary>
/// <param name="FreeModels">Models the attempts rotate through; each must be in <paramref name="PrivateFree"/>.</param>
/// <param name="PrivateFree">The free private tier from the owner's model policy.</param>
/// <param name="EscalationModel">The paid model that takes the task when no free attempt passes.</param>
public sealed record DrivenBestOfN(IReadOnlyList<string> FreeModels, IReadOnlyList<string> PrivateFree, string EscalationModel)
{
    public BestOfNOptions ToOptions() => new(FreeModels, new HashSet<string>(PrivateFree, StringComparer.Ordinal), EscalationModel);

    /// <summary>Throws an invalid_request error naming the key when a value cannot work.</summary>
    public void Validate()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(EscalationModel))
                throw new ArgumentException("escalation_model must not be empty");
            ToOptions().Validate();
        }
        catch (ArgumentException e)
        {
            throw new ChargehandException(ErrorCode.InvalidRequest, $"driven.best_of_n: {e.Message.Split(" (Parameter")[0]}", "Fix driven.best_of_n in the profile; docs/guide/reference.md lists the keys.");
        }
    }
}
