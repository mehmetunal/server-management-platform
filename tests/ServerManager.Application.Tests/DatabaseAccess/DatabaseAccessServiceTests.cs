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

public class DatabaseAccessServiceTests
{
    private readonly IServerConnectionProvider _connections = Substitute.For<IServerConnectionProvider>();
    private readonly IRemoteCommandRunner _runner = Substitute.For<IRemoteCommandRunner>();
    private readonly IRemoteCommandExecutor _executor = Substitute.For<IRemoteCommandExecutor>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly List<RemoteCommand> _commands = [];
    private readonly List<AuditEntry> _audits = [];
    private readonly DatabaseAccessService _service;
    private RemoteCommandOutput _output = new() { ExitCode = 0, Stdout = DatabaseAccessSql.OkMarker };

    public DatabaseAccessServiceTests()
    {
        var context = new RemoteExecutionContext { Connection = new SshConnectionRequest { Host = "203.0.113.10", Username = "root" } };
        _connections.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ServerConnection>.Success(new ServerConnection { ServerName = "prod-1", Context = context }));
        _executor.ExecuteAsync(Arg.Any<RemoteCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => { _commands.Add(call.Arg<RemoteCommand>()); return _output; });
        _runner.RunAsync(Arg.Any<RemoteExecutionContext>(), Arg.Any<Func<IRemoteCommandExecutor, CancellationToken, Task<ServiceResult<RemoteCommandOutput>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<IRemoteCommandExecutor, CancellationToken, Task<ServiceResult<RemoteCommandOutput>>>>()(_executor, CancellationToken.None));
        _audit.When(a => a.LogAsync(Arg.Any<AuditEntry>(), Arg.Any<CancellationToken>())).Do(call => _audits.Add(call.Arg<AuditEntry>()));
        _service = new DatabaseAccessService(_connections, _runner, _audit, NullLogger<DatabaseAccessService>.Instance);
    }

    private static DatabaseAccessRequest Request(Action<DatabaseAccessRequestBuilder>? configure = null)
    {
        var builder = new DatabaseAccessRequestBuilder();
        configure?.Invoke(builder);
        return builder.Build();
    }

    [Fact]
    public async Task Create_returns_generated_password_once_and_keeps_it_out_of_audit_and_argv()
    {
        var request = Request();

        var result = await _service.ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        var password = Assert.IsType<string>(result.Data!.GeneratedPassword);
        Assert.Equal(DatabasePasswordGenerator.DefaultLength, password.Length);

        var command = Assert.Single(_commands);
        Assert.True(command.Elevate);
        Assert.DoesNotContain(password, command.CommandText);
        Assert.DoesNotContain(request.AdminPassword, command.CommandText);
        Assert.Contains(password, command.StandardInput);
        Assert.DoesNotContain(password, command.ToString());

        var audit = Assert.Single(_audits);
        Assert.Equal("database.user_create", audit.Action);
        Assert.True(audit.IsSuccess);
        Assert.DoesNotContain(password, audit.Details);
        Assert.DoesNotContain(request.AdminPassword, audit.Details);
        Assert.Contains("app_tavla", audit.Details);
        Assert.DoesNotContain(password, result.Data.ToString());
    }

    [Fact]
    public async Task Invalid_request_never_reaches_the_server()
    {
        var result = await _service.ExecuteAsync(Request(b => b.TargetUser = "x'; DROP"), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Empty(_commands);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task Failure_is_audited_and_secrets_are_masked_in_the_error()
    {
        var request = Request();
        _output = new RemoteCommandOutput { ExitCode = 1, Stderr = $"Msg 18456: something with {request.AdminPassword} inside" };

        var result = await _service.ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.DoesNotContain(request.AdminPassword, result.Message);
        var audit = Assert.Single(_audits);
        Assert.False(audit.IsSuccess);
        Assert.DoesNotContain(request.AdminPassword, audit.Details);
    }

    [Theory]
    [InlineData("Login failed for user 'mehmet_admin'.", "parolası hatalı")]
    [InlineData("psql: error: FATAL:  password authentication failed for user \"x\"", "parolası hatalı")]
    [InlineData("Error response from daemon: No such container: foo", "Container bulunamadı")]
    [InlineData("ERROR:  permission denied to create role", "yetkisi yok")]
    public async Task Translates_common_errors(string stderr, string expected)
    {
        _output = new RemoteCommandOutput { ExitCode = 1, Stderr = stderr };

        var result = await _service.ExecuteAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Contains(expected, result.Message);
    }

    [Fact]
    public async Task Missing_ok_marker_is_not_reported_as_success()
    {
        _output = new RemoteCommandOutput { ExitCode = 0, Stdout = string.Empty };

        var result = await _service.ExecuteAsync(Request(b => b.Shortcut = DatabaseShortcut.DisableLogin), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Listing_is_read_only_and_not_audited()
    {
        _output = new RemoteCommandOutput { ExitCode = 0, Stdout = "@@row|sa|1|1\n@@row|app_tavla|0|0\n" };

        var result = await _service.ExecuteAsync(Request(b => b.Shortcut = DatabaseShortcut.ListLogins), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Logins.Count);
        Assert.Null(result.Data.GeneratedPassword);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task Disable_does_not_generate_a_password()
    {
        var result = await _service.ExecuteAsync(Request(b =>
        {
            b.Shortcut = DatabaseShortcut.DisableLogin;
            b.TargetUser = "sa";
        }), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Data!.GeneratedPassword);
        Assert.Contains("ALTER LOGIN [sa] DISABLE", Assert.Single(_commands).StandardInput);
        Assert.Equal("database.login_disable", Assert.Single(_audits).Action);
    }
}
