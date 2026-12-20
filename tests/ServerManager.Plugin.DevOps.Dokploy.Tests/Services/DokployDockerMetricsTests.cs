using ServerManager.Application.DTOs.Docker;
using ServerManager.Domain.Entities;
using ServerManager.Plugin.DevOps.Dokploy.Services;

namespace ServerManager.Plugin.DevOps.Dokploy.Tests.Services;

public class DokployDockerMetricsTests
{
    [Fact]
    public void Incomplete_samples_are_skipped_and_replicas_dont_multiply_host_limit()
    {
        var now = DateTimeOffset.UtcNow;
        var earlier = now.UtcDateTime.AddMinutes(-5);
        var metrics = DokployDockerMetrics.Build([
            new ContainerMetricSample { CollectedAt = earlier.AddMinutes(-5), ContainerName = "a", MemoryUsageBytes = 8 },
            new ContainerMetricSample { CollectedAt = earlier, ContainerName = "a", MemoryUsageBytes = 12 },
            new ContainerMetricSample { CollectedAt = earlier, ContainerName = "b", MemoryUsageBytes = 15 }
        ], [
            new DockerContainerStatsDto { Name = "a", MemoryUsageBytes = 19, MemoryLimitBytes = 100, CpuPercent = 2, NetworkRxBytes = 1_000_000 },
            new DockerContainerStatsDto { Name = "b", MemoryUsageBytes = 14, MemoryLimitBytes = 100, CpuPercent = 4, BlockWriteBytes = 3_200_000 }
        ], now);

        Assert.True(metrics.FromDocker);
        Assert.Equal([27d, 33d], metrics.Memory.Select(p => p.Value));
        Assert.Null(metrics.Memory[^1].Secondary);
        Assert.Equal(6, metrics.Cpu[^1].Value);
        Assert.Equal(1, metrics.Network[^1].Value);
        Assert.Equal(3.2, metrics.Block[^1].Secondary);
    }
}
