namespace Chargehand.Modules.Research.Internal;

/// <summary>What a Seatbelt run may ask macOS by name. A build or a test needs these; nothing is allowed by a whole class.
/// Add a name when a normal run is shown to need it.</summary>
internal static class MacOsAllowList
{
    /// <summary>Facts about the machine and the kernel. No name here answers about another process.</summary>
    internal static readonly string[] Sysctls =
    [
        "kern.argmax", "kern.boottime", "kern.hostname", "kern.hv_vmm_present", "kern.iossupportversion", "kern.maxfilesperproc",
        "kern.maxproc", "kern.ngroups", "kern.osproductversion", "kern.osrelease", "kern.ostype", "kern.osvariant_status",
        "kern.osversion", "kern.secure_kernel", "kern.usrstack", "kern.usrstack64", "kern.version", "security.mac.lockdown_mode_state",
        "sysctl.proc_cputype", "sysctl.proc_translated", "vm.loadavg",
    ];

    internal static readonly string[] SysctlPrefixes = ["hw.", "machdep.cpu."];

    /// <summary>System services every run needs: user and group lookup, logging, notifications.</summary>
    internal static readonly string[] Services =
    [
        "com.apple.system.opendirectoryd.libinfo", "com.apple.system.opendirectoryd.membership", "com.apple.system.logger",
        "com.apple.system.notification_center",
    ];

    /// <summary>Added only when the run may use the network: certificate trust and the system's network settings.</summary>
    internal static readonly string[] NetworkServices =
    [
        "com.apple.trustd", "com.apple.trustd.agent", "com.apple.networkd", "com.apple.SecurityServer",
        "com.apple.SystemConfiguration.configd", "com.apple.SystemConfiguration.DNSConfiguration",
    ];

    /// <summary>The devices a command reads; no terminal is among them.</summary>
    internal static readonly string[] Devices =
    [
        "/dev/null", "/dev/zero", "/dev/random", "/dev/urandom", "/dev/stdin", "/dev/stdout", "/dev/stderr", "/dev/dtracehelper",
    ];
}
