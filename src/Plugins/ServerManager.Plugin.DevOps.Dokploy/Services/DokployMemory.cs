using ServerManager.Application.ResourceUsage;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;

namespace ServerManager.Plugin.DevOps.Dokploy.Services;

internal static class DokployMemory
{
    public static void Apply(IReadOnlyList<DokployProjectDto> projects, IReadOnlyList<ContainerUsageFact> containers)
    {
        // Görünen ad farklı ortamlarda tekrarlanabilir. Yalnızca benzersiz Docker adlarını kullan.
        var byName = projects.SelectMany(p => p.Workloads)
            .Where(w => w.AppName is not null)
            .GroupBy(w => w.AppName!, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);

        foreach (var container in containers)
        {
            var stats = container.Stats;
            if (stats.MemoryUsageBytes <= 0 && stats.MemoryLimitBytes <= 0)
                continue;

            if (!byName.TryGetValue(Owner(container), out var workload))
                continue;

            workload.MemoryBytes = (workload.MemoryBytes ?? 0) + stats.MemoryUsageBytes;
            // Birden çok container aynı sunucu sınırını paylaşabilir.
            workload.MemoryLimitBytes = workload.ContainerCount == 0 && stats.MemoryLimitBytes > 0 ? stats.MemoryLimitBytes : null;
            workload.ContainerCount++;
        }
    }

    internal static string Owner(ContainerUsageFact container)
    {
        var labels = container.Labels;
        var name = labels.GetValueOrDefault("com.docker.compose.project")
            ?? labels.GetValueOrDefault("com.docker.stack.namespace")
            ?? labels.GetValueOrDefault("com.docker.swarm.service.name");
        if (name is not null)
            return name;

        // Etiketler okunamadıysa <servis>.<sıra>.<görev> biçimindeki Swarm adını çöz.
        var parts = container.Stats.Name.Split('.');
        return parts.Length == 3 && int.TryParse(parts[1], out _) ? parts[0] : container.Stats.Name;
    }
}
