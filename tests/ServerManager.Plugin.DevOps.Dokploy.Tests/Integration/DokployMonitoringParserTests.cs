using ServerManager.Plugin.DevOps.Dokploy.Integration;

namespace ServerManager.Plugin.DevOps.Dokploy.Tests.Integration;

public class DokployMonitoringParserTests
{
    [Fact]
    public void Reads_each_series_with_its_own_time_units_and_zero_values()
    {
        var metrics = DokployMonitoringParser.Parse("""
            {
              "cpu":[{"time":"2026-12-19T10:15:02.332Z","value":"1.83%"}],
              "memory":[{"time":"2026-12-19T10:15:02.334Z","value":{"used":"148.9MiB","total":"15.62GiB"}}],
              "block":[{"time":"2026-12-19T10:15:02Z","value":{"readMb":0,"writeMb":0}}],
              "network":[{"time":"2026-12-19T10:15:02Z","value":{"inputMb":1.1,"outputMb":0.65}}]
            }
            """)!;
        Assert.Equal(1.83, Assert.Single(metrics.Cpu).Value);
        var memory = Assert.Single(metrics.Memory);
        Assert.Equal(334, memory.Time.Millisecond);
        Assert.Equal(Math.Round(148.9 * 1024 * 1024), memory.Value);
        Assert.Equal(Math.Round(15.62 * 1024 * 1024 * 1024), memory.Secondary);
        Assert.Equal(0, Assert.Single(metrics.Block).Value);
        Assert.Equal(1.1, Assert.Single(metrics.Network).Value);
        Assert.Equal(0.65, metrics.Network[0].Secondary);
    }

    [Fact]
    public void Drops_invalid_points_and_does_not_connect_disjoint_sampling_windows()
    {
        var metrics = DokployMonitoringParser.Parse("""
            {"cpu":[{"time":"2026-12-19T09:00:00Z","value":"12%"},
                    {"time":"2026-12-19T10:00:02Z","value":2.1},
                    {"time":"bad","value":0},{"time":"2026-12-19T10:00:00Z","value":"1.5%"},
                    {"time":"2026-12-19T10:00:01Z","value":"NaN"}],
             "memory":[{"time":"2026-12-19T10:00:01Z","value":{"used":"?"}}]}
            """)!;
        Assert.Equal([1.5, 2.1], metrics.Cpu.Select(p => p.Value));
        Assert.Empty(metrics.Memory);
        Assert.Empty(metrics.Block);
        Assert.Empty(metrics.Network);
        Assert.Null(DokployMonitoringParser.Parse("<html>"));
    }
}
