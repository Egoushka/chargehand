using System.ComponentModel.DataAnnotations;
using Chargehand.Kernel;
using Microsoft.Extensions.Options;

namespace Chargehand.Modules.Runners.Api;

/// <summary>When the host has room for another session (ADR 0045). A task starts only if available memory minus <c>ReserveMb</c> covers its memory request, the working set
/// that sessions of its repository have measured (not the container's limit), and memory pressure is low; a running task is never stopped for it.</summary>
/// <param name="ReserveMb">Memory left for everything else on the host.</param>
/// <param name="MaxLoadPerCpu">A one-minute load per processor above this holds new starts; null: no load rule. It does not hold an ask at the lease door on a host that reports its CPU time and pressure.</param>
/// <param name="DefaultRequestMb">The request of a task whose repository has too few recorded peaks, and no other repository does either. Clamped to 512 MiB and the container limit.</param>
/// <param name="MaxMemoryPressure">Linux pressure stall information: new starts wait while <c>some avg10</c> of <c>/proc/pressure/memory</c> is above this percentage. A host without it skips the rule; 100 turns it off.</param>
/// <param name="MaxLandingCpuPressure">A run asking the lease door waits, and a landing's check does while another one runs, as long as <c>some avg60</c> of <c>/proc/pressure/cpu</c> is at or above this percentage.</param>
/// <param name="LandingKeyFile">A file holding the key that lets a lease claim the landing lane. Mount it where only the landing service runs; null: no ask is a landing.</param>
/// <param name="RestartGraceSeconds">For this long after a start the lease door refuses a new heavy run, so that the runs already going restore their leases first; 0 turns it off.</param>
// derive: a holder renews every 20 s (a third of its 60 s lease), and 10 s more covers a renewal held up on a loaded box.
// derive: memory 10 % is ADR 0045's limit; CPU 50 % from the replay of 24 December: open 5 of the 45 minutes of the saturation and 203 of 255 ordinary ones, which admits 106 checks against 113 with no pressure limit.
public sealed record DrivenAdmission(int ReserveMb = 1024, double? MaxLoadPerCpu = null, int DefaultRequestMb = 1536, double MaxMemoryPressure = 10.0, double MaxLandingCpuPressure = 50.0, string? LandingKeyFile = null, int RestartGraceSeconds = 30) : IValidatableObject
{
    /// <summary>The least a task's request may be, whatever the history says (MiB).</summary>
    public const int MinRequestMb = 512;

    /// <summary>Throws an invalid_request error naming the key when a value cannot work.</summary>
    public void Validate() => SettingsValidation.ThrowIfFailed(new DrivenAdmissionValidator().Validate(null, this), "driven.admission",
        "Fix driven.admission in the profile; docs/guide/driven.md lists the keys.");

    IEnumerable<ValidationResult> IValidatableObject.Validate(ValidationContext validationContext) => SettingsValidation.Results(Problems());

    private IEnumerable<string> Problems()
    {
        if (ReserveMb < 0) yield return "reserve_mb must be at least 0";
        if (MaxLoadPerCpu is <= 0) yield return "max_load_per_cpu must be above 0";
        if (DefaultRequestMb < MinRequestMb) yield return $"default_request_mb must be at least {MinRequestMb}";
        if (MaxMemoryPressure is <= 0 or > 100) yield return "max_memory_pressure must be above 0 and at most 100";
        if (MaxLandingCpuPressure is <= 0 or > 100) yield return "max_landing_cpu_pressure must be above 0 and at most 100";
        if (RestartGraceSeconds is < 0 or > 600) yield return "restart_grace_seconds must be between 0 and 600";
    }
}

/// <summary><c>driven.admission</c>'s validator, source-generated (ADR 0060).</summary>
[OptionsValidator]
public sealed partial class DrivenAdmissionValidator : IValidateOptions<DrivenAdmission>;
