using Chargehand.Server;
using Xunit;

namespace Chargehand.Tests;

public sealed class CpuSamplerTests
{
    [Fact]
    public void A_stat_file_with_spaces_and_brackets_in_the_name_gives_user_plus_system_ticks()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "42 (.NET TP (Worker)) S 1 1 1 0 -1 4194560 10 0 0 0 150 30 0 0 20 0 5 0 100 1000 100 18446744073709551615\n");
            Assert.Equal((".NET TP (Worker)", 180L), CpuSampler.Parse(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_own_process_can_be_sampled_and_a_line_names_threads_and_gc()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var a = CpuSampler.Snapshot(Environment.ProcessId);
        Assert.NotEmpty(a.Threads);
        var gc = CpuSampler.GcMark.Now();
        var line = CpuSampler.Line(a, a, gc, gc, 60, 100);
        Assert.StartsWith("cpu-sample window=60s gc0=0", line);
        Assert.Contains("top_threads=[]", line);
    }
}

public sealed class AllocSamplerTests
{
    [Fact]
    public void A_listener_reports_what_the_process_allocated_while_it_listened()
    {
        using var listener = new AllocSampler.Listener();
        var keep = new List<byte[]>();
        for (var i = 0; i < 400; i++)
            keep.Add(new byte[50_000]);
        Thread.Sleep(300);
        var line = listener.Report(1);
        Assert.StartsWith("alloc-sample window=1s total=", line);
        Assert.Contains("System.Byte[]", line);
        GC.KeepAlive(keep);
    }
}
