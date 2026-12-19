using System.Text.RegularExpressions;
using ServerManager.Domain.Enums;

namespace ServerManager.Application.DatabaseAccess;

/// <summary>
/// Kısayol girdilerinin doğrulaması. Adlar SQL'e tırnaklanarak yazılsa da önce dar bir kalıpla sınırlanır (derinlemesine savunma).
/// Parolalar satır sonu içeremez: stdin'den satır satır okunur.
/// </summary>
public static partial class DatabaseAccessRules
{
    public const int MaxPasswordLength = 256;

    /// <summary>SQL Server'ın "sınır yok" değeri (max server memory varsayılanı).</summary>
    public const long SqlServerUnlimitedMemory = 2147483647;

    /// <summary>Kısayolla verilebilecek en küçük SQL Server bellek tavanı; altı sunucuyu kullanılamaz hale getirir.</summary>
    public const int MinSqlServerMemoryMegabytes = 1024;

    public const int MaxSqlServerMemoryMegabytes = 4 * 1024 * 1024;

    /// <summary>İşletim sistemi için SQL Server'ın gördüğü bellekten en az bu kadarı boş bırakılır (sunucuda da kontrol edilir).</summary>
    public const int SqlServerOsReserveMegabytes = 1024;

    public static readonly IReadOnlyList<BackupDatabaseEngine> SupportedEngines =
        [BackupDatabaseEngine.SqlServer, BackupDatabaseEngine.PostgreSql, BackupDatabaseEngine.MySql];

    /// <summary>Kısayolla oluşturulamayan, kapatılamayan yerleşik/ayrıcalıklı hesaplar.</summary>
    private static readonly HashSet<string> ReservedUsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "sa", "root", "postgres", "admin", "administrator", "public", "guest", "dbo", "sys", "information_schema",
        "mysql", "mariadb.sys", "mysql.sys", "mysql.session", "mysql.infoschema", "debian-sys-maint", "replication", "rdsadmin"
    };

    /// <summary>Sistem veritabanlarına kısayolla kullanıcı açılmaz.</summary>
    private static readonly HashSet<string> SystemDatabases = new(StringComparer.OrdinalIgnoreCase)
    {
        "master", "model", "msdb", "tempdb", "postgres", "template0", "template1", "mysql", "sys", "performance_schema", "information_schema"
    };

    public static bool IsSupported(BackupDatabaseEngine engine) => SupportedEngines.Contains(engine);

    public static bool IsValidUserName(string? value) => value is not null && UserNameRegex().IsMatch(value);

    public static bool IsValidDatabaseName(string? value) => value is not null && DatabaseNameRegex().IsMatch(value);

    public static bool IsValidContainerName(string? value) => value is not null && ContainerNameRegex().IsMatch(value);

    public static bool IsValidMySqlHost(string? value) => value is not null && MySqlHostRegex().IsMatch(value);

    public static bool IsReservedUser(string? value) => value is not null && ReservedUsers.Contains(value);

    public static bool IsSystemDatabase(string? value) => value is not null && SystemDatabases.Contains(value);

    public static bool NeedsTargetUser(DatabaseShortcut shortcut) => shortcut is not (DatabaseShortcut.ListLogins or DatabaseShortcut.MemoryLimit);

    public static bool ChangesState(DatabaseShortcut shortcut) => shortcut is not (DatabaseShortcut.ListLogins or DatabaseShortcut.MemoryLimit);

    /// <summary>Durumu değiştiren istek mi (bellek kısayolu değer verilmezse yalnızca okur).</summary>
    public static bool ChangesState(DatabaseAccessRequest request) =>
        ChangesState(request.Shortcut) || request is { Shortcut: DatabaseShortcut.MemoryLimit, MaxMemoryMegabytes: not null };

    public static bool GeneratesPassword(DatabaseShortcut shortcut) =>
        shortcut is DatabaseShortcut.CreateUser or DatabaseShortcut.ResetPassword;

    /// <summary>MySQL'de host boşsa her yerden bağlanan uygulama kullanıcısı ('%') kabul edilir.</summary>
    public static string MySqlHost(DatabaseAccessRequest request) =>
        string.IsNullOrWhiteSpace(request.TargetHost) ? "%" : request.TargetHost.Trim();

    /// <summary>İlk hatayı döner; geçerliyse null.</summary>
    public static string? Validate(DatabaseAccessRequest request)
    {
        if (request.ServerId == Guid.Empty)
            return "Sunucu seçilmedi.";
        if (!Enum.IsDefined(request.Shortcut))
            return "Geçersiz kısayol.";
        if (!IsSupported(request.Engine))
            return "Bu veritabanı motoru desteklenmiyor. SQL Server, PostgreSQL veya MySQL / MariaDB seçin.";
        if (!string.IsNullOrEmpty(request.ContainerName) && !IsValidContainerName(request.ContainerName))
            return "Container adı geçersiz.";
        if (!IsValidUserName(request.AdminUser))
            return "Yönetici kullanıcı adı geçersiz (harf, rakam, _ ; 1-64 karakter).";
        if (string.IsNullOrEmpty(request.AdminPassword))
            return "Yönetici parolası zorunludur. Parola saklanmaz; yalnızca bu işlem için kullanılır.";
        if (!IsSafePassword(request.AdminPassword))
            return $"Yönetici parolası en fazla {MaxPasswordLength} karakter olabilir ve satır sonu içeremez.";

        if (NeedsTargetUser(request.Shortcut))
        {
            if (!IsValidUserName(request.TargetUser))
                return "Kullanıcı adı geçersiz: harfle başlamalı; yalnızca harf, rakam ve _ içerebilir (en fazla 64 karakter).";
            if (request.Engine == BackupDatabaseEngine.MySql && !IsValidMySqlHost(MySqlHost(request)))
                return "MySQL host değeri geçersiz (ör. %, localhost, 10.0.%).";
        }

        switch (request.Shortcut)
        {
            case DatabaseShortcut.CreateUser:
                if (IsReservedUser(request.TargetUser))
                    return $"'{request.TargetUser}' yerleşik/ayrıcalıklı bir hesap adıdır; uygulama için farklı bir ad seçin.";
                if (!IsValidDatabaseName(request.DatabaseName))
                    return "Veritabanı adı geçersiz (harf, rakam, _ ve - ; en fazla 128 karakter).";
                if (IsSystemDatabase(request.DatabaseName))
                    return "Sistem veritabanlarına kısayolla kullanıcı açılmaz.";
                if (!Enum.IsDefined(request.AccessLevel))
                    return "Geçersiz yetki seviyesi.";
                break;
            case DatabaseShortcut.MemoryLimit:
                if (request.Engine != BackupDatabaseEngine.SqlServer)
                    return "Bellek sınırı kısayolu yalnızca SQL Server içindir.";
                if (request.MaxMemoryMegabytes is { } mb && (mb < MinSqlServerMemoryMegabytes || mb > MaxSqlServerMemoryMegabytes))
                    return $"Bellek sınırı {MinSqlServerMemoryMegabytes} MB ile {MaxSqlServerMemoryMegabytes} MB arasında olmalı.";
                break;
            case DatabaseShortcut.DisableLogin:
                if (string.Equals(request.TargetUser, request.AdminUser, StringComparison.OrdinalIgnoreCase))
                    return "Bağlandığınız yönetici hesabını kapatamazsınız; önce başka bir yönetici hesabıyla bağlanın (aksi halde erişiminiz kilitlenir).";
                break;
        }

        return null;
    }

    public static bool IsSafePassword(string value) =>
        value.Length <= MaxPasswordLength && value.IndexOfAny(['\r', '\n', '\0']) < 0;

    public static string DisplayName(DatabaseShortcut shortcut) => shortcut switch
    {
        DatabaseShortcut.ListLogins => "Kullanıcıları listele",
        DatabaseShortcut.CreateUser => "Kullanıcı ekle",
        DatabaseShortcut.ResetPassword => "Parola yenile",
        DatabaseShortcut.DisableLogin => "Girişi kapat",
        DatabaseShortcut.EnableLogin => "Girişi aç",
        DatabaseShortcut.MemoryLimit => "SQL Server bellek sınırı",
        _ => shortcut.ToString()
    };

    public static string DisplayName(DatabaseAccessLevel level) => level switch
    {
        DatabaseAccessLevel.ReadOnly => "Salt okuma",
        DatabaseAccessLevel.ReadWrite => "Okuma ve yazma",
        DatabaseAccessLevel.Owner => "Sahip (şema değiştirebilir)",
        _ => level.ToString()
    };

    public static string DisplayName(BackupDatabaseEngine engine) => engine switch
    {
        BackupDatabaseEngine.SqlServer => "SQL Server",
        BackupDatabaseEngine.PostgreSql => "PostgreSQL",
        BackupDatabaseEngine.MySql => "MySQL / MariaDB",
        _ => engine.ToString()
    };

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,63}$")]
    private static partial Regex UserNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_-]{0,127}$")]
    private static partial Regex DatabaseNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$")]
    private static partial Regex ContainerNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9%_.:-]{1,255}$")]
    private static partial Regex MySqlHostRegex();
}
