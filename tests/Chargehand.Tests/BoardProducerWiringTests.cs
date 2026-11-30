using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class BoardProducerWiringTests
{
    [Theory]
    [InlineData(20, 5, 23, true)]
    [InlineData(20, 5, 3, true)]
    [InlineData(20, 5, 5, false)]
    [InlineData(20, 5, 12, false)]
    [InlineData(1, 5, 2, true)]
    [InlineData(1, 5, 6, false)]
    [InlineData(4, 4, 4, false)]
    public void Night_window_wraps_midnight(int start, int end, int hour, bool open) =>
        Assert.Equal(open, new HourNightWindow(start, end).IsOpen(new DateTimeOffset(2026, 11, 30, hour, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void Board_settings_need_a_wh_script_and_a_kinds_file()
    {
        Assert.Empty(new TaskPoolSettings(Database: "pool.db").Problems());
        Assert.Equal(2, new TaskPoolSettings(Database: "pool.db", Board: new BoardProducerSettings()).Problems().Count);
        Assert.Empty(new TaskPoolSettings(Database: "pool.db", Board: new BoardProducerSettings("/wh", "/kinds.toml")).Problems());
    }
}
