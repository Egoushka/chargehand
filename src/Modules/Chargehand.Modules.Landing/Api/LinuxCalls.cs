using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The few Linux calls .NET has no API for: an open that follows no symbolic link anywhere in the path, a file's link count and kind,
/// and Landlock (the kernel's per-process file rules, which a process cannot lift once it has taken them).</summary>
internal static partial class LinuxCalls
{
    internal const int ReadOnly = 0, PathOnly = 0x200000, CloseOnExec = 0x80000, NonBlocking = 0x800;
    private const long OpenAt2 = 437, CreateRuleset = 444, AddRule = 445, RestrictSelf = 446;
    private const long ResolveNoSymlinks = 0x04, CurrentDirectory = -100, RulesetVersion = 1, PathBeneath = 1;
    private const int EmptyPath = 0x1000, WantTypeAndLinks = 0x1 | 0x4, SetNoNewPrivileges = 38;
    private const int TypeMask = 0xF000, RegularFile = 0x8000, Directory = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenHow
    {
        public ulong Flags, Mode, Resolve;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RulesetAttr
    {
        public ulong HandledAccessFs, HandledAccessNet, Scoped;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PathBeneathAttr
    {
        public ulong AllowedAccess;
        public int ParentFd;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, long a, nint b, in OpenHow c, long d);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, in RulesetAttr a, long b, long c);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, nint a, long b, long c);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, long a, long b, in PathBeneathAttr c, long d);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, long a, long b);

    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static extern int Prctl(int option, long a, long b, long c, long d);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dirfd, nint path, int flags, uint mask, out StatxBuffer buffer);

    [DllImport("libc", EntryPoint = "execvp", SetLastError = true)]
    private static extern int Execvp(nint file, nint[] argv);

    [DllImport("libc", EntryPoint = "signal", SetLastError = true)]
    private static extern nint Signal(int signal, nint handler);

    internal const nint DefaultAction = 0, IgnoreSignal = 1;

    /// <summary>What a write to a closed pipe does to this process. .NET ignores the signal and an ignored signal stays ignored across exec, where a shell
    /// cannot undo it: <c>producer | head</c> would then report errors, and a shell loop that writes would never end.</summary>
    internal static void SetPipeSignal(nint action) => _ = Signal(13, action);

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern nint RealPathOf(nint path, nint resolved);

    /// <summary>The path with every symbolic link followed; null when nothing is there.</summary>
    internal static string? RealPath(string path)
    {
        var name = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            var found = RealPathOf(name, 0);
            if (found == 0)
                return null;
            var real = Marshal.PtrToStringUTF8(found);
            Marshal.FreeHGlobal(found);   // realpath allocates with malloc
            return real;
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    private static IOException Failed(string what) => new($"{what}: {Marshal.GetLastPInvokeErrorMessage()}");

    /// <summary>Opens <paramref name="path"/> only when no part of it is a symbolic link.</summary>
    internal static SafeFileHandle OpenNoLinks(string path, int flags)
    {
        var name = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            var how = new OpenHow { Flags = (ulong)(flags | CloseOnExec), Resolve = ResolveNoSymlinks };
            var fd = Syscall(OpenAt2, CurrentDirectory, name, how, Marshal.SizeOf<OpenHow>());
            return fd >= 0 ? new SafeFileHandle((nint)fd, ownsHandle: true) : throw Failed("open " + path);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    private static StatxBuffer Stat(SafeFileHandle file)
    {
        var empty = Marshal.StringToCoTaskMemUTF8("");
        try
        {
            return Statx((int)file.DangerousGetHandle(), empty, EmptyPath, WantTypeAndLinks, out var found) == 0 ? found : throw Failed("statx");
        }
        finally
        {
            Marshal.FreeCoTaskMem(empty);
        }
    }

    internal static bool IsDirectory(SafeFileHandle file) => (Stat(file).Mode & TypeMask) == Directory;

    /// <summary>A plain file with exactly one name: not a device, a pipe or a second name for a file that lives somewhere else.</summary>
    internal static bool IsOwnFile(SafeFileHandle file) => Stat(file) is var s && (s.Mode & TypeMask) == RegularFile && s.Links == 1;

    internal static long LandlockAbi() => Syscall(CreateRuleset, 0, 0, RulesetVersion);

    internal static SafeFileHandle Ruleset(RulesetAttr attr)
    {
        var fd = Syscall(CreateRuleset, attr, Marshal.SizeOf<RulesetAttr>(), 0);
        return fd >= 0 ? new SafeFileHandle((nint)fd, ownsHandle: true) : throw Failed("landlock_create_ruleset");
    }

    internal static void Allow(SafeFileHandle ruleset, SafeFileHandle beneath, ulong access)
    {
        var rule = new PathBeneathAttr { AllowedAccess = access, ParentFd = (int)beneath.DangerousGetHandle() };
        if (Syscall(AddRule, (long)ruleset.DangerousGetHandle(), PathBeneath, rule, 0) != 0)
            throw Failed("landlock_add_rule");
    }

    /// <summary>Takes the rules for the calling thread and for what it becomes through <see cref="Exec"/>: call both on one thread with nothing in between
    /// that could move to another.</summary>
    internal static void Restrict(SafeFileHandle ruleset)
    {
        if (Prctl(SetNoNewPrivileges, 1, 0, 0, 0) != 0)
            throw Failed("prctl(no_new_privs)");
        if (Syscall(RestrictSelf, (long)ruleset.DangerousGetHandle(), 0) != 0)
            throw Failed("landlock_restrict_self");
    }

    /// <summary>Replaces this process with <paramref name="argv"/>; returns only by throwing.</summary>
    internal static void Exec(IReadOnlyList<string> argv)
    {
        var native = argv.Select(Marshal.StringToCoTaskMemUTF8).Append(0).ToArray();
        SetPipeSignal(DefaultAction);
        _ = Execvp(native[0], native);
        throw Failed("exec " + argv[0]);
    }
}
