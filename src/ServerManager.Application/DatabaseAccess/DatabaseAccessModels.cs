using ServerManager.Domain.Enums;

namespace ServerManager.Application.DatabaseAccess;

/// <summary>Veritabanı kullanıcı kısayolları.</summary>
public enum DatabaseShortcut
{
    /// <summary>Kullanıcı ve girişleri listeler (salt okunur).</summary>
    ListLogins = 1,

    /// <summary>Tek bir veritabanına yetkili yeni kullanıcı; parola panelde üretilir ve bir kez gösterilir.</summary>
    CreateUser = 2,

    /// <summary>Var olan kullanıcıya yeni parola üretir ve bir kez gösterir.</summary>
    ResetPassword = 3,

    /// <summary>Girişi kapatır (SQL Server DISABLE, PostgreSQL NOLOGIN, MySQL ACCOUNT LOCK). Kullanıcı silinmez.</summary>
    DisableLogin = 4,

    /// <summary>Kapatılmış girişi yeniden açar.</summary>
    EnableLogin = 5,

    /// <summary>
    /// SQL Server bellek tavanı (max server memory). Yeniden başlatma gerektirmez. Değer verilmezse yalnızca mevcut durumu gösterir.
    /// </summary>
    MemoryLimit = 6
}

/// <summary>Yeni kullanıcının tek veritabanındaki yetkisi. Varsayılan en az yetkidir; sunucu geneli yetki verilmez.</summary>
public enum DatabaseAccessLevel
{
    ReadOnly = 1,
    ReadWrite = 2,

    /// <summary>Şema değiştirebilir (migration çalıştıran uygulamalar için). Yalnızca o veritabanında geçerlidir.</summary>
    Owner = 3
}

/// <summary>
/// Kısayol isteği. Yönetici parolası yalnızca bu istek boyunca bellekte tutulur; veritabanına, loga ve audit'e yazılmaz.
/// </summary>
public sealed record DatabaseAccessRequest
{
    public Guid ServerId { get; init; }

    public DatabaseShortcut Shortcut { get; init; }

    public BackupDatabaseEngine Engine { get; init; }

    /// <summary>Veritabanının çalıştığı container; boşsa komut sunucunun kendisinde çalışır.</summary>
    public string? ContainerName { get; init; }

    public string AdminUser { get; init; } = string.Empty;

    public string AdminPassword { get; init; } = string.Empty;

    /// <summary>İşlem yapılacak kullanıcı (listelemede kullanılmaz).</summary>
    public string? TargetUser { get; init; }

    /// <summary>MySQL kullanıcısının host kısmı (ör. %, localhost, 10.0.%). Diğer motorlarda kullanılmaz.</summary>
    public string? TargetHost { get; init; }

    /// <summary>Yeni kullanıcının yetkili olacağı tek veritabanı (yalnızca CreateUser).</summary>
    public string? DatabaseName { get; init; }

    public DatabaseAccessLevel AccessLevel { get; init; } = DatabaseAccessLevel.ReadWrite;

    /// <summary>MemoryLimit: yeni max server memory (MB); null ise yalnızca okunur.</summary>
    public int? MaxMemoryMegabytes { get; init; }

    public override string ToString() =>
        $"DatabaseAccessRequest {{ ServerId = {ServerId}, Shortcut = {Shortcut}, Engine = {Engine}, ContainerName = {ContainerName}, " +
        $"AdminUser = {AdminUser}, AdminPassword = ***, TargetUser = {TargetUser}, DatabaseName = {DatabaseName}, AccessLevel = {AccessLevel}, MaxMemoryMegabytes = {MaxMemoryMegabytes} }}";
}

public sealed record DatabaseLogin(string Name, bool IsDisabled, bool IsAdministrator);

/// <summary>SQL Server bellek durumu (MB).</summary>
/// <param name="MaxServerMemory">max server memory; <see cref="DatabaseAccessRules.SqlServerUnlimitedMemory"/> = sınır yok.</param>
/// <param name="PhysicalMemory">SQL Server'ın gördüğü fiziksel bellek (container sınırı varsa o).</param>
/// <param name="Committed">Şu an ayırdığı bellek.</param>
/// <param name="Target">Ulaşmak istediği bellek.</param>
public sealed record DatabaseMemoryStatus(long MaxServerMemory, long PhysicalMemory, long Committed, long Target)
{
    public bool IsUnlimited => MaxServerMemory >= DatabaseAccessRules.SqlServerUnlimitedMemory;
}

/// <summary>Kısayol sonucu. <see cref="GeneratedPassword"/> yalnızca bu yanıtta bulunur; hiçbir yerde saklanmaz.</summary>
public sealed record DatabaseAccessResult
{
    public string Message { get; init; } = string.Empty;

    public string? TargetUser { get; init; }

    public string? GeneratedPassword { get; init; }

    public IReadOnlyList<DatabaseLogin> Logins { get; init; } = [];

    public DatabaseMemoryStatus? Memory { get; init; }

    public override string ToString() =>
        $"DatabaseAccessResult {{ Message = {Message}, TargetUser = {TargetUser}, GeneratedPassword = {(GeneratedPassword is null ? "null" : "***")}, Logins = {Logins.Count} }}";
}
