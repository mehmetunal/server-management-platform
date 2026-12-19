using ServerManager.Application.DatabaseAccess;
using ServerManager.Domain.Enums;

namespace ServerManager.Application.Tests.DatabaseAccess;

public class DatabaseAccessRulesTests
{
    private static DatabaseAccessRequest Create(Action<DatabaseAccessRequestBuilder>? configure = null)
    {
        var builder = new DatabaseAccessRequestBuilder();
        configure?.Invoke(builder);
        return builder.Build();
    }

    [Fact]
    public void Accepts_a_valid_create_request() => Assert.Null(DatabaseAccessRules.Validate(Create()));

    [Theory]
    [InlineData("app]; DROP LOGIN sa; --")]
    [InlineData("a'--")]
    [InlineData("app user")]
    [InlineData("1app")]
    [InlineData("app\"x")]
    [InlineData("app`x")]
    [InlineData("")]
    public void Rejects_user_names_that_could_break_out_of_sql(string name) =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b => b.TargetUser = name)));

    [Theory]
    [InlineData("db]; SHUTDOWN; --")]
    [InlineData("db name")]
    [InlineData("db'x")]
    public void Rejects_invalid_database_names(string name) =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b => b.DatabaseName = name)));

    [Theory]
    [InlineData("db; rm -rf /")]
    [InlineData("$(reboot)")]
    [InlineData("-it")]
    public void Rejects_container_names_that_could_inject_shell(string name) =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b => b.ContainerName = name)));

    [Theory]
    [InlineData("sa")]
    [InlineData("SA")]
    [InlineData("root")]
    [InlineData("postgres")]
    public void Refuses_to_create_reserved_accounts(string name) =>
        Assert.Contains("yerleşik", DatabaseAccessRules.Validate(Create(b => b.TargetUser = name)));

    [Theory]
    [InlineData("master")]
    [InlineData("mysql")]
    [InlineData("template1")]
    public void Refuses_system_databases(string name) =>
        Assert.Contains("Sistem", DatabaseAccessRules.Validate(Create(b => b.DatabaseName = name)));

    [Fact]
    public void Refuses_to_disable_the_connected_admin_account() =>
        Assert.Contains("kilitlenir", DatabaseAccessRules.Validate(Create(b =>
        {
            b.Shortcut = DatabaseShortcut.DisableLogin;
            b.AdminUser = "mehmet_admin";
            b.TargetUser = "MEHMET_ADMIN";
        })));

    [Fact]
    public void Allows_disabling_sa_with_another_admin() =>
        Assert.Null(DatabaseAccessRules.Validate(Create(b =>
        {
            b.Shortcut = DatabaseShortcut.DisableLogin;
            b.AdminUser = "mehmet_admin";
            b.TargetUser = "sa";
        })));

    [Theory]
    [InlineData("pass\nDROP")]
    [InlineData("pass\r")]
    [InlineData("")]
    public void Rejects_admin_passwords_that_break_the_stdin_protocol(string password) =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b => b.AdminPassword = password)));

    [Fact]
    public void Rejects_unsupported_engines() =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b => b.Engine = BackupDatabaseEngine.Redis)));

    [Fact]
    public void Rejects_invalid_mysql_host() =>
        Assert.NotNull(DatabaseAccessRules.Validate(Create(b =>
        {
            b.Engine = BackupDatabaseEngine.MySql;
            b.TargetHost = "%' OR '1'='1";
        })));

    [Fact]
    public void Listing_needs_no_target_user() =>
        Assert.Null(DatabaseAccessRules.Validate(Create(b =>
        {
            b.Shortcut = DatabaseShortcut.ListLogins;
            b.TargetUser = null;
            b.DatabaseName = null;
        })));
}

internal sealed class DatabaseAccessRequestBuilder
{
    public DatabaseShortcut Shortcut { get; set; } = DatabaseShortcut.CreateUser;
    public BackupDatabaseEngine Engine { get; set; } = BackupDatabaseEngine.SqlServer;
    public string? ContainerName { get; set; } = "mssql-iokfme";
    public string AdminUser { get; set; } = "mehmet_admin";
    public string AdminPassword { get; set; } = "Admin-Test-Pw-1";
    public string? TargetUser { get; set; } = "app_tavla";
    public string? TargetHost { get; set; }
    public string? DatabaseName { get; set; } = "game_tavla";
    public DatabaseAccessLevel AccessLevel { get; set; } = DatabaseAccessLevel.ReadWrite;
    public int? MaxMemoryMegabytes { get; set; }

    public DatabaseAccessRequest Build() => new()
    {
        ServerId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Shortcut = Shortcut,
        Engine = Engine,
        ContainerName = ContainerName,
        AdminUser = AdminUser,
        AdminPassword = AdminPassword,
        TargetUser = TargetUser,
        TargetHost = TargetHost,
        DatabaseName = DatabaseName,
        AccessLevel = AccessLevel,
        MaxMemoryMegabytes = MaxMemoryMegabytes
    };
}
