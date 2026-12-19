using System.Diagnostics;
using ServerManager.Application.DatabaseAccess;
using ServerManager.Domain.Enums;
using ServerManager.Infrastructure.DatabaseAccess;

namespace ServerManager.Application.Tests.DatabaseAccess;

/// <summary>
/// Üretilen komutu yerel bir SQL Server container'ında gerçekten çalıştırır (SSH yerine yerel sh). Yalnızca
/// SM_TEST_MSSQL_CONTAINER, SM_TEST_MSSQL_SA_PASSWORD ve SM_TEST_MSSQL_DATABASE tanımlıysa çalışır; canlı veriye dokunmaz.
/// </summary>
public class DatabaseAccessLiveSqlServerTests
{
    private static readonly string? Container = Environment.GetEnvironmentVariable("SM_TEST_MSSQL_CONTAINER");
    private static readonly string? SaPassword = Environment.GetEnvironmentVariable("SM_TEST_MSSQL_SA_PASSWORD");
    private static readonly string? Database = Environment.GetEnvironmentVariable("SM_TEST_MSSQL_DATABASE");

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(DatabaseAccessRequest request, string? password)
    {
        var script = DatabaseAccessSql.Build(request, password);
        var info = new ProcessStartInfo("sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(DatabaseAccessCommands.Command(request, script));
        using var process = Process.Start(info)!;
        await process.StandardInput.WriteAsync(DatabaseAccessCommands.StandardInput(request, script).AsMemory(), TestContext.Current.CancellationToken);
        process.StandardInput.Close();
        var stdout = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, stdout, stderr);
    }

    private static DatabaseAccessRequest Request(DatabaseShortcut shortcut, string user, string adminUser = "sa", string? adminPassword = null) => new()
    {
        ServerId = Guid.NewGuid(),
        Shortcut = shortcut,
        Engine = BackupDatabaseEngine.SqlServer,
        ContainerName = Container,
        AdminUser = adminUser,
        AdminPassword = adminPassword ?? SaPassword!,
        TargetUser = user,
        DatabaseName = Database,
        AccessLevel = DatabaseAccessLevel.ReadOnly
    };

    [Fact]
    public async Task Create_reset_disable_enable_and_list_work_on_a_real_sql_server()
    {
        Assert.SkipWhen(Container is null || SaPassword is null || Database is null, "SM_TEST_MSSQL_* tanımlı değil.");
        var user = "app_it_" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var first = DatabasePasswordGenerator.Generate();
            var create = await RunAsync(Request(DatabaseShortcut.CreateUser, user), first);
            Assert.True(create.ExitCode == 0, create.Stderr);
            Assert.Contains(DatabaseAccessSql.OkMarker, create.Stdout);

            // Yeni kullanıcı kendi parolasıyla bağlanabilir ve listeyi okuyabilir (yönetici olmadan).
            var listAsUser = await RunAsync(Request(DatabaseShortcut.ListLogins, user, adminUser: user, adminPassword: first), null);
            Assert.True(listAsUser.ExitCode == 0, listAsUser.Stderr);

            var duplicate = await RunAsync(Request(DatabaseShortcut.CreateUser, user), DatabasePasswordGenerator.Generate());
            Assert.NotEqual(0, duplicate.ExitCode);
            Assert.Contains("zaten var", duplicate.Stderr + duplicate.Stdout);

            var second = DatabasePasswordGenerator.Generate();
            var reset = await RunAsync(Request(DatabaseShortcut.ResetPassword, user), second);
            Assert.True(reset.ExitCode == 0, reset.Stderr);
            var oldPassword = await RunAsync(Request(DatabaseShortcut.ListLogins, user, adminUser: user, adminPassword: first), null);
            Assert.NotEqual(0, oldPassword.ExitCode);

            Assert.Equal(0, (await RunAsync(Request(DatabaseShortcut.DisableLogin, user), null)).ExitCode);
            var list = await RunAsync(Request(DatabaseShortcut.ListLogins, user), null);
            Assert.Contains(DatabaseAccessSql.ParseLogins(list.Stdout), l => l.Name == user && l.IsDisabled && !l.IsAdministrator);
            var disabledLogin = await RunAsync(Request(DatabaseShortcut.ListLogins, user, adminUser: user, adminPassword: second), null);
            Assert.NotEqual(0, disabledLogin.ExitCode);

            Assert.Equal(0, (await RunAsync(Request(DatabaseShortcut.EnableLogin, user), null)).ExitCode);
            Assert.Equal(0, (await RunAsync(Request(DatabaseShortcut.ListLogins, user, adminUser: user, adminPassword: second), null)).ExitCode);
        }
        finally
        {
            var cleanup = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "exec", "-e", "SQLCMDPASSWORD", Container!, "/opt/mssql-tools18/bin/sqlcmd", "-C", "-I", "-S", "localhost", "-U", "sa",
                         "-Q", $"IF DB_ID(N'{Database}') IS NOT NULL EXEC (N'USE [{Database}]; IF USER_ID(N''{user}'') IS NOT NULL DROP USER [{user}]'); IF SUSER_ID(N'{user}') IS NOT NULL DROP LOGIN [{user}];" })
                cleanup.ArgumentList.Add(arg);
            cleanup.Environment["SQLCMDPASSWORD"] = SaPassword;
            using var process = Process.Start(cleanup)!;
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Memory_limit_is_applied_without_restart_and_rejects_values_above_physical_memory()
    {
        Assert.SkipWhen(Container is null || SaPassword is null, "SM_TEST_MSSQL_* tanımlı değil.");
        DatabaseAccessRequest Memory(int? megabytes) =>
            Request(DatabaseShortcut.MemoryLimit, "unused") with { TargetUser = null, DatabaseName = null, MaxMemoryMegabytes = megabytes };
        try
        {
            var before = await RunAsync(Memory(null), null);
            Assert.True(before.ExitCode == 0, before.Stderr);
            var status = DatabaseAccessSql.ParseMemory(before.Stdout);
            Assert.NotNull(status);

            var set = await RunAsync(Memory(2048), null);
            Assert.True(set.ExitCode == 0, set.Stderr);
            Assert.Equal(2048, DatabaseAccessSql.ParseMemory(set.Stdout)!.MaxServerMemory);

            // Sunucunun gördüğü bellekten fazlası reddedilir ve değer değişmez.
            var tooHigh = await RunAsync(Memory((int)Math.Min(status.PhysicalMemory + 4096, DatabaseAccessRules.MaxSqlServerMemoryMegabytes)), null);
            Assert.NotEqual(0, tooHigh.ExitCode);
            Assert.Contains("çok yakın", tooHigh.Stderr + tooHigh.Stdout, StringComparison.Ordinal);
            Assert.Equal(2048, DatabaseAccessSql.ParseMemory((await RunAsync(Memory(null), null)).Stdout)!.MaxServerMemory);
        }
        finally
        {
            // Test container'ını varsayılana döndür (sınır yok).
            var reset = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "exec", "-e", "SQLCMDPASSWORD=" + SaPassword, Container!, "/opt/mssql-tools18/bin/sqlcmd", "-C", "-S", "localhost", "-U", "sa", "-Q",
                         "EXEC sp_configure 'show advanced options', 1; RECONFIGURE; EXEC sp_configure 'max server memory (MB)', 2147483647; RECONFIGURE;" })
                reset.ArgumentList.Add(arg);
            using var process = Process.Start(reset)!;
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }
}
