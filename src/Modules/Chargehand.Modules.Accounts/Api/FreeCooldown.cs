namespace Chargehand.Modules.Accounts.Api;

/// <summary>Free models that hit a rate limit, remembered across runs so the next run skips them instead of paying a failed call each (ADR 0104).</summary>
public sealed class FreeCooldown(TimeSpan span, TimeProvider? clock = null)
{
    private readonly Dictionary<string, DateTimeOffset> _until = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public void Cool(string model)
    {
        lock (_until)
            _until[model] = _clock.GetUtcNow() + span;
    }

    /// <summary>The models still cooling now; expired ones are forgotten.</summary>
    public IReadOnlySet<string> Cooling()
    {
        var now = _clock.GetUtcNow();
        lock (_until)
        {
            foreach (var gone in _until.Where(e => e.Value <= now).Select(e => e.Key).ToList())
                _until.Remove(gone);
            return new HashSet<string>(_until.Keys);
        }
    }
}
