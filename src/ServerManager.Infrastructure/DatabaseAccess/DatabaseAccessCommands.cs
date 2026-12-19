using ServerManager.Application.DatabaseAccess;
using ServerManager.Domain.Enums;
using ServerManager.Infrastructure.Ssh;

namespace ServerManager.Infrastructure.DatabaseAccess;

/// <summary>
/// Kısayol SQL'ini çalıştıran kabuk komutu. stdin'in ilk satırı yönetici parolasıdır ve istemcinin ortam değişkenine aktarılır
/// (SQLCMDPASSWORD / PGPASSWORD / MYSQL_PWD); stdin'in geri kalanı SQL'dir ve istemciye doğrudan akar. Böylece ne parolalar
/// ne de SQL (yeni parolayı içerir) komut satırında, process listesinde veya diskte görünür.
/// </summary>
public static class DatabaseAccessCommands
{
    public const int ToolMissingExitCode = 4;
    public const int DatabaseMissingExitCode = 5;

    private const string ReadPassword = "IFS= read -r SM_DB_PASSWORD || true\n";

    private const string DetectSqlCmd =
        "if [ -x /opt/mssql-tools18/bin/sqlcmd ]; then SMQ='/opt/mssql-tools18/bin/sqlcmd -C'\n" +
        "elif [ -x /opt/mssql-tools/bin/sqlcmd ]; then SMQ=/opt/mssql-tools/bin/sqlcmd\n" +
        "elif command -v sqlcmd >/dev/null 2>&1; then SMQ='sqlcmd -C'\n" +
        "else echo 'sqlcmd bulunamadı' >&2; exit 4; fi\n";

    private const string DetectMySql =
        "if command -v mysql >/dev/null 2>&1; then SMC=mysql\n" +
        "elif command -v mariadb >/dev/null 2>&1; then SMC=mariadb\n" +
        "else echo 'mysql/mariadb istemcisi bulunamadı' >&2; exit 4; fi\n";

    /// <summary>Komut satırı; <see cref="StandardInput"/> ile birlikte çalıştırılır.</summary>
    public static string Command(DatabaseAccessRequest request, DatabaseAccessScript script)
    {
        var user = ShellQuote.Quote(request.AdminUser);
        var body = request.Engine switch
        {
            // -b: hatada sıfırdan farklı çıkış, -x: $(...) sqlcmd değişkenlerini işleme, -I: QUOTED_IDENTIFIER ON, -h -1 -W: yalın çıktı.
            BackupDatabaseEngine.SqlServer =>
                "export SQLCMDPASSWORD=\"$SM_DB_PASSWORD\"\n" + DetectSqlCmd +
                $"exec $SMQ -S localhost -U {user} -b -x -I -h -1 -W -i /dev/stdin\n",
            BackupDatabaseEngine.PostgreSql =>
                "export PGPASSWORD=\"$SM_DB_PASSWORD\"\n" +
                $"command -v psql >/dev/null 2>&1 || {{ echo 'psql bulunamadı' >&2; exit {ToolMissingExitCode}; }}\n" +
                $"exec psql -X -q -A -t -v ON_ERROR_STOP=1 {(script.SingleTransaction ? "-1 " : string.Empty)}-h 127.0.0.1 -U {user}" +
                $"{(script.Database is null ? string.Empty : " -d " + ShellQuote.Quote(script.Database))} -f -\n",
            BackupDatabaseEngine.MySql =>
                "export MYSQL_PWD=\"$SM_DB_PASSWORD\"\n" + DetectMySql +
                MySqlPrecheck(user, script.RequiredDatabase) +
                $"exec $SMC --protocol=TCP -h 127.0.0.1 -u {user} -N -B\n",
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Engine, "Desteklenmeyen motor.")
        };

        var shell = ReadPassword + body;
        return string.IsNullOrWhiteSpace(request.ContainerName)
            ? "sh -c " + ShellQuote.Quote(shell)
            : $"docker exec -i {ShellQuote.Quote(request.ContainerName)} sh -c {ShellQuote.Quote(shell)}";
    }

    public static string StandardInput(DatabaseAccessRequest request, DatabaseAccessScript script) =>
        request.AdminPassword + "\n" + script.Sql;

    /// <summary>MySQL olmayan veritabanına da GRANT verir; önce veritabanının var olduğu doğrulanır (sorgu yalnızca adı içerir).</summary>
    private static string MySqlPrecheck(string user, string? database)
    {
        if (database is null)
            return string.Empty;

        var query = $"SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = {DatabaseAccessSqlQuoting.MySqlString(database)}";
        return
            $"SMN=$($SMC --protocol=TCP -h 127.0.0.1 -u {user} -N -B -e {ShellQuote.Quote(query)} </dev/null) || exit $?\n" +
            $"if [ \"$SMN\" != 1 ]; then echo {ShellQuote.Quote("Veritabanı bulunamadı: " + database)} >&2; exit {DatabaseMissingExitCode}; fi\n";
    }
}
