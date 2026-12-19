using NSubstitute;
using ServerManager.Application.Common;
using ServerManager.Application.DatabaseAccess;
using ServerManager.Application.DTOs.AuditLogs;
using ServerManager.Application.DTOs.Ssh;
using ServerManager.Application.Interfaces.Services;
using ServerManager.Application.Interfaces.Ssh;
using ServerManager.Domain.Enums;
using ServerManager.Infrastructure.DatabaseAccess;
using Microsoft.Extensions.Logging.Abstractions;

namespace ServerManager.Application.Tests.DatabaseAccess;

public class DatabaseMemoryLimitTests
{
    private static DatabaseAccessRequest Request(int? megabytes = null, BackupDatabaseEngine engine = BackupDatabaseEngine.SqlServer) =>
        new DatabaseAccessRequestBuilder
        {
            Shortcut = DatabaseShortcut.MemoryLimit,
            Engine = engine,
            TargetUser = null,
            DatabaseName = null,
            MaxMemoryMegabytes = megabytes
        }.Build();

    [Fact]
    public void Memory_limit_needs_no_target_user_and_only_changes_state_with_a_value()
    {
        Assert.Null(DatabaseAccessRules.Validate(Request()));
        Assert.Null(DatabaseAccessRules.Validate(Request(4096)));
        Assert.False(DatabaseAccessRules.ChangesState(Request()));
        Assert.True(DatabaseAccessRules.ChangesState(Request(4096)));
    }

    [Theory]
    [InlineData(512)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5_000_000)]
    public void Out_of_range_limits_are_rejected(int megabytes) =>
        Assert.NotNull(DatabaseAccessRules.Validate(Request(megabytes)));

    [Theory]
    [InlineData(BackupDatabaseEngine.PostgreSql)]
    [InlineData(BackupDatabaseEngine.MySql)]
    public void Memory_limit_is_sql_server_only(BackupDatabaseEngine engine) =>
        Assert.Contains("yalnızca SQL Server", DatabaseAccessRules.Validate(Request(4096, engine)), StringComparison.Ordinal);

    [Fact]
    public void Read_only_variant_changes_no_configuration()
    {
        var sql = DatabaseAccessSql.Build(Request(), null).Sql;

        Assert.DoesNotContain("sp_configure", sql, StringComparison.Ordinal);
        Assert.Contains(DatabaseAccessSql.MemoryPrefix, sql, StringComparison.Ordinal);
        Assert.Contains(DatabaseAccessSql.OkMarker, sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Setting_the_limit_reconfigures_without_restart_and_guards_the_os()
    {
        var sql = DatabaseAccessSql.Build(Request(4608), null).Sql;

        Assert.Contains("EXEC sys.sp_configure N'max server memory (MB)', 4608; RECONFIGURE;", sql, StringComparison.Ordinal);
        Assert.Contains("IF 4608 > @physical_mb - 1024 THROW 51004", sql, StringComparison.Ordinal);
        // "show advanced options" önceki değerine döner.
        Assert.Contains("IF @advanced = 0 BEGIN EXEC sys.sp_configure N'show advanced options', 0; RECONFIGURE; END;", sql, StringComparison.Ordinal);
        Assert.True(sql.IndexOf("THROW 51004", StringComparison.Ordinal) < sql.IndexOf("max server memory (MB)', 4608", StringComparison.Ordinal));
        Assert.DoesNotContain("SHUTDOWN", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Memory_status_is_parsed()
    {
        var status = DatabaseAccessSql.ParseMemory("Configuration option changed.\n@@mem|2147483647|15990|3480|3600\n@@ok\n");

        Assert.NotNull(status);
        Assert.True(status.IsUnlimited);
        Assert.Equal(15990, status.PhysicalMemory);
        Assert.Equal(3480, status.Committed);
        Assert.Null(DatabaseAccessSql.ParseMemory("@@mem|x|1|2|3"));
        Assert.False(new DatabaseMemoryStatus(4608, 15990, 3480, 3600).IsUnlimited);
    }

    // ---- Servis ---------------------------------------------------------------------------------------------------

    private readonly List<RemoteCommand> _commands = [];
    private readonly List<AuditEntry> _audits = [];
    private RemoteCommandOutput _output = new() { ExitCode = 0, Stdout = "@@mem|4608|15990|3480|3600\n@@ok\n" };

    private DatabaseAccessService Service()
    {
        var connections = Substitute.For<IServerConnectionProvider>();
        var runner = Substitute.For<IRemoteCommandRunner>();
        var executor = Substitute.For<IRemoteCommandExecutor>();
        var audit = Substitute.For<IAuditLogService>();
        var context = new RemoteExecutionContext { Connection = new SshConnectionRequest { Host = "203.0.113.10", Username = "root" } };
        connections.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ServerConnection>.Success(new ServerConnection { ServerName = "prod-1", Context = context }));
        executor.ExecuteAsync(Arg.Any<RemoteCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => { _commands.Add(call.Arg<RemoteCommand>()); return _output; });
        runner.RunAsync(Arg.Any<RemoteExecutionContext>(), Arg.Any<Func<IRemoteCommandExecutor, CancellationToken, Task<ServiceResult<RemoteCommandOutput>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<IRemoteCommandExecutor, CancellationToken, Task<ServiceResult<RemoteCommandOutput>>>>()(executor, CancellationToken.None));
        audit.When(a => a.LogAsync(Arg.Any<AuditEntry>(), Arg.Any<CancellationToken>())).Do(call => _audits.Add(call.Arg<AuditEntry>()));
        return new DatabaseAccessService(connections, runner, audit, NullLogger<DatabaseAccessService>.Instance);
    }

    [Fact]
    public async Task Setting_the_limit_is_audited_without_password_and_returns_status()
    {
        var request = Request(4608);

        var result = await Service().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(4608, result.Data!.Memory!.MaxServerMemory);
        Assert.Null(result.Data.GeneratedPassword);
        var command = Assert.Single(_commands);
        Assert.DoesNotContain(request.AdminPassword, command.CommandText);
        var audit = Assert.Single(_audits);
        Assert.Equal("database.memory_limit", audit.Action);
        Assert.Contains("4608 MB", audit.Details, StringComparison.Ordinal);
        Assert.DoesNotContain(request.AdminPassword, audit.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reading_the_status_is_not_audited()
    {
        _output = new RemoteCommandOutput { ExitCode = 0, Stdout = "@@mem|2147483647|15990|3480|3600\n@@ok\n" };

        var result = await Service().ExecuteAsync(Request(), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.True(result.Data!.Memory!.IsUnlimited);
        Assert.Contains("sınırı yok", result.Message, StringComparison.Ordinal);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task Too_high_limit_reported_by_the_server_fails_and_is_audited()
    {
        _output = new RemoteCommandOutput { ExitCode = 1, Stderr = "Msg 51004, Level 16, State 1: İstenen sınır (20000 MB) sunucunun belleğine çok yakın" };

        var result = await Service().ExecuteAsync(Request(20000), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Contains("çok yakın", result.Message, StringComparison.Ordinal);
        Assert.False(Assert.Single(_audits).IsSuccess);
    }

    [Fact]
    public async Task Missing_status_line_is_a_failure()
    {
        _output = new RemoteCommandOutput { ExitCode = 0, Stdout = "@@ok\n" };

        Assert.False((await Service().ExecuteAsync(Request(4096), TestContext.Current.CancellationToken)).IsSuccess);
    }
}
