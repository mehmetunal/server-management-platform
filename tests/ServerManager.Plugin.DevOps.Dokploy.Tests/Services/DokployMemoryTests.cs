using ServerManager.Application.DTOs.Docker;
using ServerManager.Application.ResourceUsage;
using ServerManager.Plugin.DevOps.Dokploy.Integration;
using ServerManager.Plugin.DevOps.Dokploy.Services;

namespace ServerManager.Plugin.DevOps.Dokploy.Tests.Services;

public class DokployMemoryTests
{
    private static ContainerUsageFact Container(string name, long bytes, string? label = null, string value = "") =>
        new(new DockerContainerStatsDto { Name = name, MemoryUsageBytes = bytes },
            label is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [label] = value });

    [Fact]
    public void Groups_swarm_replicas_and_compose_without_matching_similar_names()
    {
        var projects = DokployProjectParser.Parse("""
            [{"name":"Group","environments":[{"name":"production",
             "applications":[{"name":"api","appName":"api-prod"}],
             "compose":[{"appName":"web"}],"redis":[{"appName":"cache"}]}]}]
            """)!;
        DokployMemory.Apply(projects, [
            Container("api-prod.1.a", 10, "com.docker.swarm.service.name", "api-prod"),
            Container("api-prod.2.b", 15),
            Container("api-prod-legacy.1.c", 300),
            Container("web-db-1", 50, "com.docker.compose.project", "web"),
            Container("web_php.1.a", 25, "com.docker.stack.namespace", "web"),
            Container("cache", 0)
        ]);

        var project = Assert.Single(projects);
        Assert.Equal(100, project.MemoryBytes);
        Assert.Equal(2, project.MeasuredCount);
        Assert.Equal(25, project.Workloads[0].MemoryBytes);
        Assert.Equal(2, project.Workloads[0].ContainerCount);
        Assert.Equal(75, project.Workloads[1].MemoryBytes);
        Assert.Null(project.Workloads[2].MemoryBytes);
    }

    [Fact]
    public void Missing_or_ambiguous_identifiers_are_not_guessed_from_display_names()
    {
        var projects = DokployProjectParser.Parse("""
            [{"applications":[{"name":"web"},{"appName":"shared"}]},{"redis":[{"appName":"shared"}]}]
            """)!;
        DokployMemory.Apply(projects, [Container("web", 50), Container("shared", 100)]);
        Assert.All(projects, project => Assert.Null(project.MemoryBytes));
    }
}
