using ServerManager.Domain.Enums;

namespace ServerManager.Application.DatabaseAccess;

/// <summary>Bir kısayolun sunucuda çalışacak SQL'i. <see cref="Sql"/> stdin ile verilir; komut satırına yazılmaz.</summary>
/// <param name="Database">Bağlanılacak veritabanı (PostgreSQL); null ise motorun varsayılanı.</param>
/// <param name="SingleTransaction">Tüm betik tek transaction'da çalışır (PostgreSQL; hata olursa hiçbir değişiklik kalmaz).</param>
/// <param name="RequiredDatabase">Betikten önce varlığı kontrol edilecek veritabanı (MySQL GRANT olmayan veritabanına da izin verir).</param>
public sealed record DatabaseAccessScript(string Sql, string? Database = null, bool SingleTransaction = false, string? RequiredDatabase = null);

/// <summary>
/// Kısayolların SQL'i. Girdiler <see cref="DatabaseAccessRules"/> ile doğrulanmış olmalıdır; adlar ayrıca motorun kurallarıyla
/// tırnaklanır. Liste satırları <c>@@row|ad|kapalı(0/1)|yönetici(0/1)</c>, başarılı değişiklik <c>@@ok</c> yazar.
/// </summary>
public static class DatabaseAccessSql
{
    public const string RowPrefix = "@@row|";
    public const string OkMarker = "@@ok";
    public const string MemoryPrefix = "@@mem|";

    /// <param name="password">CreateUser / ResetPassword için üretilmiş parola; diğerlerinde null.</param>
    /// <param name="postgresVerifier">PostgreSQL'e düz parola yerine gönderilecek SCRAM doğrulayıcısı.</param>
    public static DatabaseAccessScript Build(DatabaseAccessRequest request, string? password, string? postgresVerifier = null)
    {
        var error = DatabaseAccessRules.Validate(request);
        if (error is not null)
            throw new ArgumentException(error, nameof(request));
        if (DatabaseAccessRules.GeneratesPassword(request.Shortcut) && string.IsNullOrEmpty(password))
            throw new ArgumentException("Parola üretilmedi.", nameof(password));

        return request.Engine switch
        {
            BackupDatabaseEngine.SqlServer => SqlServer(request, password),
            BackupDatabaseEngine.PostgreSql => Postgres(request, postgresVerifier ?? (password is null ? null : PostgresScram.CreateVerifier(password))),
            BackupDatabaseEngine.MySql => MySql(request, password),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Engine, "Desteklenmeyen motor.")
        };
    }

    // ---- SQL Server --------------------------------------------------------------------------------------------

    private static DatabaseAccessScript SqlServer(DatabaseAccessRequest r, string? password)
    {
        const string header = "SET NOCOUNT ON; SET XACT_ABORT ON;\n";
        var user = r.TargetUser ?? string.Empty;
        var login = SqlServerId(user);
        var ok = $"SELECT '{OkMarker}';\n";
        var mustExist = $"IF SUSER_ID({SqlServerString(user)}) IS NULL THROW 51003, {SqlServerString("Kullanıcı bulunamadı: " + user)}, 1;\n";

        var sql = r.Shortcut switch
        {
            DatabaseShortcut.ListLogins =>
                $"SELECT '{RowPrefix}' + name + '|' + CAST(is_disabled AS varchar(1)) + '|' + CAST(ISNULL(IS_SRVROLEMEMBER('sysadmin', name), 0) AS varchar(1)) " +
                "FROM sys.server_principals WHERE type IN ('S', 'U', 'G') AND name NOT LIKE '##%' ORDER BY name;\n",
            DatabaseShortcut.CreateUser => SqlServerCreate(r, password!),
            DatabaseShortcut.ResetPassword => mustExist + $"ALTER LOGIN {login} WITH PASSWORD = {SqlServerString(password!)};\n" + ok,
            DatabaseShortcut.DisableLogin => mustExist + $"ALTER LOGIN {login} DISABLE;\n" + ok,
            DatabaseShortcut.EnableLogin => mustExist + $"ALTER LOGIN {login} ENABLE;\n" + ok,
            DatabaseShortcut.MemoryLimit => SqlServerMemory(r.MaxMemoryMegabytes) + ok,
            _ => throw new ArgumentOutOfRangeException(nameof(r))
        };
        return new DatabaseAccessScript(header + sql);
    }

    /// <summary>
    /// max server memory'yi ayarlar (RECONFIGURE; yeniden başlatma gerekmez) ve durumu <c>@@mem|sınır|fiziksel|ayrılan|hedef</c> olarak yazar.
    /// İşletim sistemine en az <see cref="DatabaseAccessRules.SqlServerOsReserveMegabytes"/> bırakmayan değer reddedilir.
    /// "show advanced options" kapalıysa işlemden sonra yeniden kapatılır.
    /// </summary>
    private static string SqlServerMemory(int? megabytes)
    {
        var status =
            $"SELECT '{MemoryPrefix}' + CONVERT(varchar(20), (SELECT CONVERT(bigint, value_in_use) FROM sys.configurations WHERE name = N'max server memory (MB)')) " +
            "+ '|' + CONVERT(varchar(20), physical_memory_kb / 1024) + '|' + CONVERT(varchar(20), committed_kb / 1024) + '|' + CONVERT(varchar(20), committed_target_kb / 1024) " +
            "FROM sys.dm_os_sys_info;\n";
        if (megabytes is not { } mb)
            return status;

        var value = mb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var reserve = DatabaseAccessRules.SqlServerOsReserveMegabytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return
            "DECLARE @physical_mb bigint = (SELECT physical_memory_kb / 1024 FROM sys.dm_os_sys_info);\n" +
            $"IF {value} > @physical_mb - {reserve} THROW 51004, {SqlServerString($"İstenen sınır ({value} MB) sunucunun belleğine çok yakın; işletim sistemine en az {reserve} MB kalmalı.")}, 1;\n" +
            "DECLARE @advanced int = (SELECT CONVERT(int, value_in_use) FROM sys.configurations WHERE name = N'show advanced options');\n" +
            "IF @advanced = 0 BEGIN EXEC sys.sp_configure N'show advanced options', 1; RECONFIGURE; END;\n" +
            $"EXEC sys.sp_configure N'max server memory (MB)', {value}; RECONFIGURE;\n" +
            "IF @advanced = 0 BEGIN EXEC sys.sp_configure N'show advanced options', 0; RECONFIGURE; END;\n" +
            status;
    }

    /// <summary>Login, ilgili veritabanında kullanıcı ve rol üyeliği. Veritabanı adımı başarısız olursa login geri silinir.</summary>
    private static string SqlServerCreate(DatabaseAccessRequest r, string password)
    {
        var user = r.TargetUser!;
        var db = r.DatabaseName!;
        var login = SqlServerId(user);
        var roles = r.AccessLevel switch
        {
            DatabaseAccessLevel.ReadOnly => new[] { "db_datareader" },
            DatabaseAccessLevel.ReadWrite => ["db_datareader", "db_datawriter"],
            _ => ["db_owner"]
        };
        var inner = $"CREATE USER {login} FOR LOGIN {login}; " +
                    string.Concat(roles.Select(role => $"ALTER ROLE {SqlServerId(role)} ADD MEMBER {login}; ")) +
                    (r.AccessLevel == DatabaseAccessLevel.ReadWrite ? $"GRANT EXECUTE TO {login};" : string.Empty);

        return
            $"IF DB_ID({SqlServerString(db)}) IS NULL THROW 51001, {SqlServerString("Veritabanı bulunamadı: " + db)}, 1;\n" +
            $"IF SUSER_ID({SqlServerString(user)}) IS NOT NULL THROW 51002, {SqlServerString("Bu kullanıcı zaten var: " + user)}, 1;\n" +
            $"CREATE LOGIN {login} WITH PASSWORD = {SqlServerString(password)}, CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = {SqlServerId(db)};\n" +
            "BEGIN TRY\n" +
            $"  EXEC {SqlServerId(db)}.sys.sp_executesql {SqlServerString(inner)};\n" +
            "END TRY\n" +
            "BEGIN CATCH\n" +
            $"  DROP LOGIN {login};\n" +
            "  THROW;\n" +
            "END CATCH;\n" +
            $"SELECT '{OkMarker}';\n";
    }

    internal static string SqlServerId(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    internal static string SqlServerString(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    // ---- PostgreSQL --------------------------------------------------------------------------------------------

    private static DatabaseAccessScript Postgres(DatabaseAccessRequest r, string? verifier)
    {
        const string maintenance = "postgres";
        var role = r.TargetUser is null ? null : PostgresId(r.TargetUser);

        return r.Shortcut switch
        {
            DatabaseShortcut.ListLogins => new(
                $"SELECT '{RowPrefix}' || rolname || '|' || (NOT rolcanlogin)::int || '|' || rolsuper::int FROM pg_roles WHERE rolname !~ '^pg_' ORDER BY rolname;\n",
                maintenance),
            DatabaseShortcut.CreateUser => new(PostgresCreate(r, verifier!), r.DatabaseName, SingleTransaction: true),
            DatabaseShortcut.ResetPassword => new($"ALTER ROLE {role} PASSWORD {PostgresString(verifier!)};\nSELECT '{OkMarker}';\n", maintenance, true),
            DatabaseShortcut.DisableLogin => new($"ALTER ROLE {role} NOLOGIN;\nSELECT '{OkMarker}';\n", maintenance, true),
            DatabaseShortcut.EnableLogin => new($"ALTER ROLE {role} LOGIN;\nSELECT '{OkMarker}';\n", maintenance, true),
            _ => throw new ArgumentOutOfRangeException(nameof(r))
        };
    }

    /// <summary>Hedef veritabanına bağlanıp tek transaction'da çalışır; rol ve yetkiler ya hep birlikte oluşur ya hiç oluşmaz.</summary>
    private static string PostgresCreate(DatabaseAccessRequest r, string verifier)
    {
        var role = PostgresId(r.TargetUser!);
        var db = PostgresId(r.DatabaseName!);
        var (tables, sequences, schema) = r.AccessLevel switch
        {
            DatabaseAccessLevel.ReadOnly => ("SELECT", "SELECT", "USAGE"),
            DatabaseAccessLevel.ReadWrite => ("SELECT, INSERT, UPDATE, DELETE", "USAGE, SELECT, UPDATE", "USAGE"),
            _ => ("ALL PRIVILEGES", "ALL PRIVILEGES", "USAGE, CREATE")
        };

        return
            $"CREATE ROLE {role} LOGIN PASSWORD {PostgresString(verifier)} NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;\n" +
            $"GRANT CONNECT, TEMPORARY ON DATABASE {db} TO {role};\n" +
            $"GRANT {schema} ON SCHEMA public TO {role};\n" +
            $"GRANT {tables} ON ALL TABLES IN SCHEMA public TO {role};\n" +
            $"GRANT {sequences} ON ALL SEQUENCES IN SCHEMA public TO {role};\n" +
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT {tables} ON TABLES TO {role};\n" +
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT {sequences} ON SEQUENCES TO {role};\n" +
            $"SELECT '{OkMarker}';\n";
    }

    internal static string PostgresId(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static string PostgresString(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    // ---- MySQL / MariaDB ---------------------------------------------------------------------------------------

    private static DatabaseAccessScript MySql(DatabaseAccessRequest r, string? password)
    {
        var account = r.TargetUser is null ? null : $"{MySqlString(r.TargetUser)}@{MySqlString(DatabaseAccessRules.MySqlHost(r))}";
        var ok = $"SELECT '{OkMarker}';\n";

        return r.Shortcut switch
        {
            DatabaseShortcut.ListLogins => new(
                $"SELECT CONCAT('{RowPrefix}', user, '@', host, '|', IF(account_locked = 'Y', 1, 0), '|', IF(Super_priv = 'Y', 1, 0)) FROM mysql.user ORDER BY user, host;\n"),
            DatabaseShortcut.CreateUser => new(
                $"CREATE USER {account} IDENTIFIED BY {MySqlString(password!)};\n" +
                $"GRANT {MySqlPrivileges(r.AccessLevel)} ON {MySqlId(r.DatabaseName!)}.* TO {account};\n" + ok,
                RequiredDatabase: r.DatabaseName),
            DatabaseShortcut.ResetPassword => new($"ALTER USER {account} IDENTIFIED BY {MySqlString(password!)};\n" + ok),
            DatabaseShortcut.DisableLogin => new($"ALTER USER {account} ACCOUNT LOCK;\n" + ok),
            DatabaseShortcut.EnableLogin => new($"ALTER USER {account} ACCOUNT UNLOCK;\n" + ok),
            _ => throw new ArgumentOutOfRangeException(nameof(r))
        };
    }

    private static string MySqlPrivileges(DatabaseAccessLevel level) => level switch
    {
        DatabaseAccessLevel.ReadOnly => "SELECT",
        DatabaseAccessLevel.ReadWrite => "SELECT, INSERT, UPDATE, DELETE, EXECUTE",
        _ => "ALL PRIVILEGES"
    };

    internal static string MySqlId(string name) => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>NO_BACKSLASH_ESCAPES kapalıyken \ kaçış karakteridir; hem \ hem ' kaçışlanır.</summary>
    internal static string MySqlString(string value) =>
        "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Liste çıktısını okur; işaretsiz satırlar (uyarılar, başlıklar) yok sayılır.</summary>
    public static DatabaseMemoryStatus? ParseMemory(string output)
    {
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(MemoryPrefix, StringComparison.Ordinal));
        var parts = line?[MemoryPrefix.Length..].Split('|');
        if (parts is not { Length: 4 })
            return null;

        var values = parts.Select(p => long.TryParse(p, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : (long?)null).ToArray();
        return values.Any(v => v is null) ? null : new DatabaseMemoryStatus(values[0]!.Value, values[1]!.Value, values[2]!.Value, values[3]!.Value);
    }

    public static IReadOnlyList<DatabaseLogin> ParseLogins(string output) =>
        output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(RowPrefix, StringComparison.Ordinal))
            .Select(line => line[RowPrefix.Length..].Split('|'))
            .Where(parts => parts.Length == 3 && parts[0].Length > 0)
            .Select(parts => new DatabaseLogin(parts[0], parts[1] == "1", parts[2] == "1"))
            .ToList();
}

/// <summary>Altyapı katmanının (ör. ön kontrol sorguları) aynı kaçış kurallarını kullanması için.</summary>
public static class DatabaseAccessSqlQuoting
{
    public static string MySqlString(string value) => DatabaseAccessSql.MySqlString(value);
}
