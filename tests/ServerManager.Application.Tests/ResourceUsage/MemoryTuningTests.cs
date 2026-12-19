using ServerManager.Application.DTOs.Docker;
using ServerManager.Application.ResourceUsage;
using ServerManager.Infrastructure.ServerSystem;

namespace ServerManager.Application.Tests.ResourceUsage;

public class MemoryTuningTests
{
    private const long Gb = 1024L * 1024 * 1024;

    /// <summary>16 GB, 8 çekirdekli sunucu; bellek ve yük sağlıklı (yalnızca bellek ayarı bulguları çıksın).</summary>
    private static ResourceSnapshot Snapshot(int cores = 8) => new()
    {
        CpuCores = cores,
        Load1 = 0.5,
        Memory = new MemoryInfo(16 * 1024 * 1024, 7_800_000, 2_000_000, 100_000, 5_000_000, 0, 4_000_000, 3_700_000),
        Cpu = new CpuBreakdown(5, 2, 92, 1, 0, "vmstat"),
        OomSource = "journal"
    };

    private static ContainerUsage Container(string name, string image, long usageBytes, long limitBytes = 0, params (string Key, string Value)[] settings) =>
        new(new DockerContainerStatsDto { Name = name, MemoryUsageBytes = usageBytes, MemoryLimitBytes = limitBytes > 0 ? limitBytes : 16 * Gb },
            Owner: null, ComposeProject: null,
            new ContainerMemoryProfile(name, image, limitBytes, settings.ToDictionary(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase)));

    private static ContainerUsage Api(string name, params (string Key, string Value)[] extra) =>
        Container(name, "registry/" + name + ":latest", 300 * 1024 * 1024, 0, [("DOTNET_VERSION", "10.0.1"), .. extra]);

    [Fact]
    public void Profile_detects_sql_server_and_dotnet_and_gc_mode()
    {
        var sql = new ContainerMemoryProfile("mssql", "mcr.microsoft.com/mssql/server:2022-latest", 0, new Dictionary<string, string>());
        var api = new ContainerMemoryProfile("api", "my/api", 0, new Dictionary<string, string> { ["ASPNET_VERSION"] = "10.0.1" });
        var workstation = api with { Settings = new Dictionary<string, string> { ["DOTNET_VERSION"] = "10", ["DOTNET_gcServer"] = "0" } };

        Assert.True(sql.IsSqlServer);
        Assert.False(sql.SqlServerCapped);
        Assert.True(api.IsDotnet);
        Assert.True(api.UsesServerGc);
        Assert.Equal("Server GC", api.GcModeText);
        Assert.False(workstation.UsesServerGc);
        Assert.Equal("Workstation GC", workstation.GcModeText);
        Assert.False(sql.IsDotnet);
    }

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(4L * 1024 * 1024 * 1024, null, true)]
    [InlineData(0, "4096", true)]
    [InlineData(0, "abc", false)]
    public void Sql_server_is_capped_by_container_limit_or_env(long limit, string? env, bool capped)
    {
        var settings = env is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["MSSQL_MEMORY_LIMIT_MB"] = env };
        Assert.Equal(capped, new ContainerMemoryProfile("db", "mcr.microsoft.com/mssql/server", limit, settings).SqlServerCapped);
    }

    [Theory]
    [InlineData(16L * 1024 * 1024, 3_400L * 1024 * 1024, 4608)] // 16 GB, 3,4 GB kullanım → kullanım + 1 GB, 256'ya yuvarlı
    [InlineData(16L * 1024 * 1024, 500L * 1024 * 1024, 4096)]   // az kullanım → belleğin dörtte biri
    [InlineData(4L * 1024 * 1024, 3_000L * 1024 * 1024, 2048)]  // küçük sunucu → işletim sistemine 2 GB kalır
    [InlineData(2L * 1024 * 1024, 100L * 1024 * 1024, 1024)]    // alt sınır 1 GB
    public void Recommended_sql_server_limit_leaves_room_for_the_os(long totalKb, long usageBytes, int expected) =>
        Assert.Equal(expected, ContainerMemoryRules.RecommendedSqlServerMegabytes(totalKb, usageBytes));

    [Fact]
    public void Unlimited_sql_server_gets_a_warning_with_target_and_recommendation()
    {
        var sql = Container("mssql-iokfme", "mcr.microsoft.com/mssql/server:2022-latest", 3_400L * 1024 * 1024);

        var findings = ResourceHeuristics.Evaluate(Snapshot(), null, null, [sql]);

        var finding = Assert.Single(findings, f => f.Action == FindingAction.SqlServerMemory);
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("mssql-iokfme", finding.Target);
        Assert.Contains("4608 MB", finding.Detail, StringComparison.Ordinal);
        Assert.Contains("yeniden başlatmadan", finding.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Capped_sql_server_is_not_reported()
    {
        var sql = Container("mssql", "mcr.microsoft.com/mssql/server:2022-latest", 3 * Gb, 0, ("MSSQL_MEMORY_LIMIT_MB", "4096"));

        Assert.DoesNotContain(ResourceHeuristics.Evaluate(Snapshot(), null, null, [sql]), f => f.Action == FindingAction.SqlServerMemory);
    }

    [Fact]
    public void Many_server_gc_apis_on_a_multicore_host_suggest_conserve_memory()
    {
        var findings = ResourceHeuristics.Evaluate(Snapshot(), null, null, [Api("pis7-api"), Api("batak-api"), Api("tavla-api")]);

        var finding = Assert.Single(findings, f => f.Action == FindingAction.MemorySettings);
        Assert.StartsWith("3 .NET container'ı", finding.Title, StringComparison.Ordinal);
        Assert.Contains(ContainerMemoryRules.RecommendedGcSetting, finding.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Tuned_or_few_dotnet_containers_or_few_cores_are_not_reported()
    {
        var tuned = new[] { Api("a", ("DOTNET_GCConserveMemory", "5")), Api("b", ("DOTNET_gcServer", "0")), Api("c", ("DOTNET_GCHeapHardLimit", "0x10000000")) };

        Assert.DoesNotContain(ResourceHeuristics.Evaluate(Snapshot(), null, null, tuned), f => f.Action == FindingAction.MemorySettings);
        Assert.DoesNotContain(ResourceHeuristics.Evaluate(Snapshot(), null, null, [Api("a"), Api("b")]), f => f.Action == FindingAction.MemorySettings);
        Assert.DoesNotContain(ResourceHeuristics.Evaluate(Snapshot(cores: 2), null, null, [Api("a"), Api("b"), Api("c")]), f => f.Action == FindingAction.MemorySettings);
    }

    [Fact]
    public void Parser_reads_profiles_and_keeps_only_allowed_settings()
    {
        const string output = """
            @@ss:profiles
            @@c|/mssql-iokfme|mcr.microsoft.com/mssql/server:2022-latest|0
            env|MSSQL_MEMORY_LIMIT_MB=4096
            env|MSSQL_SA_PASSWORD=should-never-be-kept
            @@c|/pis7-api|registry/pis7:latest|536870912
            env|dotnet_gcserver=0
            env|DOTNET_VERSION=10.0.1
            env|ConnectionStrings__Default=Server=x;Password=secret
            @@c|broken
            @@ss:end
            """;

        var profiles = ResourceParser.ParseMemoryProfiles(output);

        Assert.Equal(2, profiles.Count);
        var sql = profiles[0];
        Assert.Equal("mssql-iokfme", sql.Name);
        Assert.Equal(4096, sql.SqlServerMemoryLimitMegabytes);
        Assert.False(sql.Settings.ContainsKey("MSSQL_SA_PASSWORD"));
        var api = profiles[1];
        Assert.Equal(536870912, api.LimitBytes);
        Assert.True(api.IsDotnet);
        Assert.False(api.UsesServerGc);
        Assert.Equal(2, api.Settings.Count);
        Assert.DoesNotContain(profiles.SelectMany(p => p.Settings.Values), v => v.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public void Profile_command_filters_environment_on_the_server()
    {
        var command = ResourceCommands.MemoryProfiles;

        Assert.Contains("docker inspect", command, StringComparison.Ordinal);
        Assert.Contains("awk", command, StringComparison.Ordinal);
        Assert.Contains("mssql_memory_limit_mb", command, StringComparison.Ordinal);
        Assert.Contains("dotnet_gcserver", command, StringComparison.Ordinal);
        Assert.DoesNotContain("password", command, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unlimited_containers_are_marked_in_the_container_table()
    {
        var unlimited = Container("redis", "redis:7", 50 * 1024 * 1024);
        var limited = Container("api", "my/api", 50 * 1024 * 1024, 512L * 1024 * 1024);
        var unknown = new ContainerUsage(new DockerContainerStatsDto { Name = "x" }, null, null);

        Assert.True(unlimited.Unlimited);
        Assert.False(limited.Unlimited);
        Assert.False(unknown.Unlimited);
    }
}
