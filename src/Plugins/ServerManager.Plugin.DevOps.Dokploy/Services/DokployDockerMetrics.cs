using ServerManager.Application.DTOs.Docker;
using ServerManager.Domain.Entities;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;

namespace ServerManager.Plugin.DevOps.Dokploy.Services;

internal static class DokployDockerMetrics
{
    public static DokployMonitoringDto Build(IReadOnlyList<ContainerMetricSample> history, DockerContainerStatsDto[] current, DateTimeOffset now)
    {
        var cpu = new List<DokployMetricPoint>();
        var memory = new List<DokployMetricPoint>();
        var disk = new List<DokployMetricPoint>();
        var network = new List<DokployMetricPoint>();
        const double mb = 1_000_000;
        // Geçmişte eksik replica varsa toplamı olduğundan düşük göstermeyin.
        var names = current.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var group in history.GroupBy(s => s.CollectedAt).OrderBy(g => g.Key))
        {
            if (group.Count() != names.Count || !names.SetEquals(group.Select(s => s.ContainerName)))
                continue;

            var time = new DateTimeOffset(DateTime.SpecifyKind(group.Key, DateTimeKind.Utc));
            if (time >= now) continue;
            cpu.Add(new(time, group.Sum(s => s.CpuPercent)));
            memory.Add(new(time, group.Sum(s => s.MemoryUsageBytes)));
            disk.Add(new(time, group.Sum(s => s.BlockReadBytes) / mb, group.Sum(s => s.BlockWriteBytes) / mb));
            network.Add(new(time, group.Sum(s => s.NetworkRxBytes) / mb, group.Sum(s => s.NetworkTxBytes) / mb));
        }

        cpu.Add(new(now, current.Sum(s => s.CpuPercent)));
        memory.Add(new(now, current.Sum(s => s.MemoryUsageBytes), current.Length == 1 ? current[0].MemoryLimitBytes : null));
        disk.Add(new(now, current.Sum(s => s.BlockReadBytes) / mb, current.Sum(s => s.BlockWriteBytes) / mb));
        network.Add(new(now, current.Sum(s => s.NetworkRxBytes) / mb, current.Sum(s => s.NetworkTxBytes) / mb));
        return new(cpu, memory, disk, network, FromDocker: true);
    }
}
