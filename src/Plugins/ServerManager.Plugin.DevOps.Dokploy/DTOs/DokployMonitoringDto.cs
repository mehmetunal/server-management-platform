namespace ServerManager.Plugin.DevOps.Dokploy.DTOs;

/// <summary>CPU yüzde, bellek bayt, disk ve ağ Dokploy'un bildirdiği MB cinsindendir.</summary>
public sealed record DokployMonitoringDto(
    IReadOnlyList<DokployMetricPoint> Cpu,
    IReadOnlyList<DokployMetricPoint> Memory,
    IReadOnlyList<DokployMetricPoint> Block,
    IReadOnlyList<DokployMetricPoint> Network,
    bool FromDocker = false);

public sealed record DokployMetricPoint(DateTimeOffset Time, double Value, double? Secondary = null);
