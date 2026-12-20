namespace ServerManager.Plugin.DevOps.Dokploy.DTOs;

/// <summary>Dokploy projesinin özeti. API yanıtındaki parola ve ortam değişkenleri bilinçli olarak alınmaz.</summary>
public sealed class DokployProjectDto
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }

    public DateTime? CreatedAt { get; init; }

    public int EnvironmentCount { get; init; }

    public IReadOnlyList<DokployWorkloadDto> Workloads { get; init; } = [];

    public int ApplicationCount => Workloads.Count(w => w.Kind == "applications");

    public int ComposeCount => Workloads.Count(w => w.Kind == "compose");

    public int DatabaseCount => Workloads.Count - ApplicationCount - ComposeCount;

    public int MeasuredCount => Workloads.Count(w => w.MemoryBytes.HasValue);

    public long? MemoryBytes => MeasuredCount == 0 ? null : Workloads.Sum(w => w.MemoryBytes);
}

public sealed class DokployWorkloadDto
{
    internal string? Id { get; init; }
    public required string Name { get; set; }
    public required string Kind { get; init; }
    public string? Environment { get; init; }
    internal string? AppName { get; set; }
    internal bool IsIdle { get; set; }
    public long? MemoryBytes { get; internal set; }
    public long? MemoryLimitBytes { get; internal set; }
    public int ContainerCount { get; internal set; }
}

public sealed record DokployProjectsDto(IReadOnlyList<DokployProjectDto> Projects, string? MemoryNotice);
