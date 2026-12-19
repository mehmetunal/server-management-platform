namespace ServerManager.Application.ResourceUsage;

/// <summary>Container'ın bellekle ilgili ayarları (docker inspect).</summary>
/// <param name="Name">Container adı (baştaki "/" olmadan).</param>
/// <param name="Image">İmaj adı.</param>
/// <param name="LimitBytes">HostConfig.Memory; 0 = sınır yok.</param>
/// <param name="Settings">
/// Yalnızca <see cref="ContainerMemoryRules.SettingKeys"/> içindeki ortam değişkenleri. Diğerleri (parolalar, bağlantı dizeleri)
/// sunucuda süzülür; panele hiç gelmez.
/// </param>
public sealed record ContainerMemoryProfile(string Name, string Image, long LimitBytes, IReadOnlyDictionary<string, string> Settings)
{
    public bool HasLimit => LimitBytes > 0;

    public bool IsSqlServer =>
        Image.Contains("mssql/server", StringComparison.OrdinalIgnoreCase) ||
        Image.Contains("azure-sql-edge", StringComparison.OrdinalIgnoreCase) ||
        Settings.ContainsKey(ContainerMemoryRules.SqlServerMemoryLimit);

    /// <summary>Microsoft .NET imajları DOTNET_VERSION / ASPNET_VERSION tanımlar; kendi imajınız bunlardan türetilmişse de görünür.</summary>
    public bool IsDotnet =>
        Settings.ContainsKey("DOTNET_VERSION") || Settings.ContainsKey("ASPNET_VERSION") || Settings.ContainsKey("ASPNETCORE_VERSION") ||
        Image.Contains("dotnet/aspnet", StringComparison.OrdinalIgnoreCase) ||
        Image.Contains("dotnet/runtime", StringComparison.OrdinalIgnoreCase);

    /// <summary>MSSQL_MEMORY_LIMIT_MB (SQL Server'ın kendi bellek tavanı).</summary>
    public int? SqlServerMemoryLimitMegabytes =>
        Settings.TryGetValue(ContainerMemoryRules.SqlServerMemoryLimit, out var value) && int.TryParse(value, out var mb) && mb > 0 ? mb : null;

    /// <summary>SQL Server'ın belleği bir şeyle sınırlı mı (container limiti veya MSSQL_MEMORY_LIMIT_MB).</summary>
    public bool SqlServerCapped => HasLimit || SqlServerMemoryLimitMegabytes is not null;

    /// <summary>DOTNET_gcServer=0 değilse ASP.NET Core varsayılanı Server GC'dir.</summary>
    public bool UsesServerGc =>
        !Settings.TryGetValue(ContainerMemoryRules.GcServer, out var value) || !ContainerMemoryRules.IsFalse(value);

    /// <summary>Belleği azaltan bir GC ayarı (ConserveMemory, HeapHardLimit) ya da container limiti var mı.</summary>
    public bool HasGcMemoryTuning =>
        HasLimit ||
        Settings.ContainsKey(ContainerMemoryRules.GcConserveMemory) ||
        Settings.ContainsKey(ContainerMemoryRules.GcHeapHardLimit) ||
        Settings.ContainsKey(ContainerMemoryRules.GcHeapHardLimitPercent);

    public string GcModeText => !IsDotnet ? "—" : UsesServerGc ? "Server GC" : "Workstation GC";
}

public static class ContainerMemoryRules
{
    public const string SqlServerMemoryLimit = "MSSQL_MEMORY_LIMIT_MB";
    public const string GcServer = "DOTNET_gcServer";
    public const string GcConserveMemory = "DOTNET_GCConserveMemory";
    public const string GcHeapHardLimit = "DOTNET_GCHeapHardLimit";
    public const string GcHeapHardLimitPercent = "DOTNET_GCHeapHardLimitPercent";

    /// <summary>Önerilen .NET ayarı: düşük trafikli API'lerde belleği belirgin azaltır, Server GC'yi kapatmaz.</summary>
    public const string RecommendedGcSetting = "DOTNET_GCConserveMemory=5";

    /// <summary>Sunucudan okunmasına izin verilen ortam değişkenleri; hepsi bellek ayarı veya sürüm bilgisidir, sır içermez.</summary>
    public static readonly IReadOnlyList<string> SettingKeys =
    [
        SqlServerMemoryLimit, GcServer, GcConserveMemory, GcHeapHardLimit, GcHeapHardLimitPercent,
        "DOTNET_VERSION", "ASPNET_VERSION", "ASPNETCORE_VERSION"
    ];

    /// <summary>SQL Server'ın Linux'ta varsayılan tavanı: fiziksel belleğin yaklaşık %80'i.</summary>
    public const double SqlServerDefaultShare = 0.8;

    /// <summary>
    /// Paylaşılan sunucuda önerilen SQL Server tavanı (MB): toplam belleğin dörtte biri ile şu anki kullanımın 1 GB fazlasından büyüğü
    /// (önbellek hemen boşaltılmasın). İşletim sistemi ve diğer container'lar için en az 2 GB bırakılır, 1 GB'ın altına inilmez.
    /// 256 MB katlarına yukarı yuvarlanır.
    /// </summary>
    public static int RecommendedSqlServerMegabytes(long totalKilobytes, long currentUsageBytes)
    {
        var totalMb = totalKilobytes / 1024;
        var wanted = Math.Max(totalMb / 4, currentUsageBytes / (1024 * 1024) + 1024);
        var rounded = (wanted + 255) / 256 * 256;
        var value = Math.Max(1024, Math.Min(rounded, totalMb - 2048));
        return (int)value;
    }

    public static bool IsFalse(string value) =>
        value.Trim() is "0" or "0x0" || value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
}
