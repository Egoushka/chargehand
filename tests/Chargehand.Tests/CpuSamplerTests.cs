using Chargehand.Kernel;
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

    [Fact]
    public void A_line_names_the_work_sources_that_grew_in_the_window_largest_first()
    {
        var marks = CpuSampler.Snapshot(Environment.ProcessId);
        var before = CpuSampler.GcMark.Now();
        WorkCounters.Add("test small", 2);
        WorkCounters.Add("test big", 7);
        var after = CpuSampler.GcMark.Now();

        var line = CpuSampler.Line(marks, marks, before, after, 60, 100);

        // Other tests of this assembly may add their own sources in the same window, so the two are found by name and compared by place.
        Assert.Contains("test big:7", line);
        Assert.Contains("test small:2", line);
        Assert.True(line.IndexOf("test big:7", StringComparison.Ordinal) < line.IndexOf("test small:2", StringComparison.Ordinal));
        Assert.Contains(" work=[] ", CpuSampler.Line(marks, marks, after, after, 60, 100));
    }
}
