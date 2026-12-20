using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using ServerManager.Application.Auditing;
using ServerManager.Application.Common;
using ServerManager.Application.DTOs.AuditLogs;
using ServerManager.Application.DTOs.Ssh;
using ServerManager.Application.DTOs.Docker;
using ServerManager.Application.ResourceUsage;
using ServerManager.Application.Interfaces;
using ServerManager.Application.Interfaces.Repositories;
using ServerManager.Application.Interfaces.Services;
using ServerManager.Application.Interfaces.ServerSystem;
using ServerManager.Application.Interfaces.Ssh;
using ServerManager.Application.Services;
using ServerManager.Domain.Entities;
using ServerManager.Domain.Enums;
using ServerManager.Plugin.DevOps.Dokploy.Core;
using ServerManager.Plugin.DevOps.Dokploy.Domain;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;
using ServerManager.Plugin.DevOps.Dokploy.Services;
using ServerManager.Plugin.DevOps.Dokploy.Tests.Fakes;
using ServerManager.Plugin.DevOps.Dokploy.Validators;

namespace ServerManager.Plugin.DevOps.Dokploy.Tests.Services;

public class DokployServiceTests
{
    private const string ServerName = "web-01";
    private const string BaseUrl = "http://203.0.113.10:3000";

    private readonly Guid _serverId = Guid.NewGuid();
    private readonly Server _server;
    private readonly IServerRepository _serverRepository = Substitute.For<IServerRepository>();
    private readonly IServerConnectionProvider _connectionProvider = Substitute.For<IServerConnectionProvider>();
    private readonly IResourceUsageInspector _inspector = Substitute.For<IResourceUsageInspector>();
    private readonly IDokployRepository _repository = Substitute.For<IDokployRepository>();
    private readonly IDokployProvider _provider = Substitute.For<IDokployProvider>();
    private readonly IDokployApiClient _apiClient = Substitute.For<IDokployApiClient>();
    private readonly FakeSecretProtector _protector = new();
    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IDokployInstallObserver _observer = Substitute.For<IDokployInstallObserver>();
    private readonly RemoteExecutionContext _context = new() { Connection = new SshConnectionRequest { Host = "203.0.113.10", Username = "root" } };
    private readonly DokployActor _actor = new("user-1", "admin@example.com", "198.51.100.7");
    private readonly DokployService _service;

    public DokployServiceTests()
    {
        _server = new Server { Id = _serverId, Name = ServerName, IpAddress = "203.0.113.10" };
        _serverRepository.GetByIdAsync(_serverId, Arg.Any<CancellationToken>()).Returns(_server);
        _connectionProvider.GetAsync(_serverId, Arg.Any<CancellationToken>())
            .Returns(ServiceResult<ServerConnection>.Success(new ServerConnection { ServerId = _serverId, ServerName = ServerName, Context = _context }));
        _provider.GatherFactsAsync(_context, Arg.Any<DokployOptions>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<DokployHostFacts>.Success(HealthyFacts()));
        _apiClient.ProbeHealthAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new DokployHttpProbeResult(true, 25, "ok"));
        _repository.GetInstallationsAsync(_serverId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        _currentUser.UserName.Returns("admin@example.com");

        _service = new DokployService(
            _serverRepository,
            _connectionProvider,
            new MemoryCache(new MemoryCacheOptions()),
            _inspector,
            _repository,
            _provider,
            _apiClient,
            _protector,
            _auditLog,
            _currentUser,
            new DokploySettingsDtoValidator(),
            new DokployInstallRequestDtoValidator(),
            Options.Create(new DokployOptions { StartupTimeoutSeconds = 15 }),
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 3, 12, 0, 0, TimeSpan.Zero)),
            NullLogger<DokployService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DokployHostFacts HealthyFacts(string swarm = "inactive") => new()
    {
        OsId = "ubuntu",
        Kernel = "Linux",
        Architecture = "x86_64",
        UserId = 0,
        ContainerKind = "none",
        MemoryKb = 4L * 1024 * 1024,
        DiskAvailableKb = 80L * 1024 * 1024,
        CurlAvailable = true,
        BashAvailable = true,
        DockerInstalled = false,
        SwarmState = swarm,
        ListeningPorts = [22],
        ScriptReachable = true,
        RegistryReachable = true
    };

    private static DokployHostStatusDto InstalledHost() => new()
    {
        DockerAvailable = true,
        SwarmActive = true,
        Services = [new DokployServiceDto { Name = "dokploy", Image = "dokploy/dokploy:v0.25.3", RunningReplicas = 1, DesiredReplicas = 1 }],
        Containers = [new DokployContainerDto { Name = "dokploy-traefik", State = "running" }],
        ImageTag = "v0.25.3",
        LocalHealthy = true
    };

    private DokployInstallation RunningInstallation() => new()
    {
        ServerId = _serverId,
        ServerName = ServerName,
        ScriptUrl = "https://dokploy.com/install.sh",
        Status = DokployInstallationStatus.Running
    };

    private Task AssertAuditedAsync(string action, bool isSuccess) =>
        _auditLog.Received(1).LogAsync(
            Arg.Is<AuditEntry>(e => e.Action == action && e.IsSuccess == isSuccess && e.EntityId == _serverId.ToString() && e.TargetName == ServerName),
            Arg.Any<CancellationToken>());

    [Theory]
    [InlineData("Web-01")]
    [InlineData("other")]
    public async Task Begin_requires_exact_server_name(string confirmation)
    {
        var result = await _service.BeginInstallationAsync(_serverId, new DokployInstallRequestDto { ConfirmationName = confirmation }, _actor, Ct);

        Assert.Equal(ServiceErrorType.Validation, result.ErrorType);
        await _repository.DidNotReceiveWithAnyArgs().AddInstallationAsync(default!, Ct);
    }

    [Fact]
    public async Task Begin_rejects_when_installation_is_running()
    {
        _repository.GetRunningInstallationAsync(_serverId, Arg.Any<CancellationToken>()).Returns(RunningInstallation());

        var result = await _service.BeginInstallationAsync(_serverId, new DokployInstallRequestDto { ConfirmationName = ServerName }, _actor, Ct);

        Assert.Equal(ServiceErrorType.Conflict, result.ErrorType);
        await _provider.DidNotReceiveWithAnyArgs().GatherFactsAsync(default!, default!, Ct);
    }

    [Fact]
    public async Task Begin_rejects_incompatible_server()
    {
        _provider.GatherFactsAsync(_context, Arg.Any<DokployOptions>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<DokployHostFacts>.Success(HealthyFacts(swarm: "active")));

        var result = await _service.BeginInstallationAsync(_serverId, new DokployInstallRequestDto { ConfirmationName = ServerName }, _actor, Ct);

        Assert.Equal(ServiceErrorType.Validation, result.ErrorType);
        Assert.Contains("Docker Swarm", result.Message);
        await _repository.DidNotReceiveWithAnyArgs().AddInstallationAsync(default!, Ct);
    }

    [Fact]
    public async Task Begin_records_running_installation_and_audits_actor()
    {
        var result = await _service.BeginInstallationAsync(_serverId, new DokployInstallRequestDto { ConfirmationName = $" {ServerName} ", Version = "v0.25.3" }, _actor, Ct);

        Assert.True(result.IsSuccess);
        await _repository.Received(1).AddInstallationAsync(
            Arg.Is<DokployInstallation>(i => i.Id == result.Data
                                             && i.Status == DokployInstallationStatus.Running
                                             && i.RequestedVersion == "v0.25.3"
                                             && i.UserName == _actor.UserName
                                             && i.IpAddress == _actor.IpAddress),
            Arg.Any<CancellationToken>());
        await _auditLog.Received(1).LogAsync(
            Arg.Is<AuditEntry>(e => e.Action == DokployAuditActions.InstallStart && e.UserNameOverride == _actor.UserName && e.Details!.Contains("v0.25.3")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Successful_run_creates_instance_and_completes_record()
    {
        var installation = RunningInstallation();
        _repository.GetInstallationAsync(installation.Id, Arg.Any<CancellationToken>()).Returns(installation);
        _provider.RunInstallScriptAsync(_context, Arg.Any<DokployInstallPlan>(), Arg.Any<IDokployInstallObserver>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<DokployScriptResult>.Success(new DokployScriptResult { ExitCode = 0, Sha256 = new string('a', 64) }));
        _provider.IsLocallyHealthyAsync(_context, 3000, Arg.Any<CancellationToken>()).Returns(true);
        _provider.GetStatusAsync(_context, 3000, Arg.Any<CancellationToken>()).Returns(ServiceResult<DokployHostStatusDto>.Success(InstalledHost()));

        var result = await _service.RunInstallationAsync(installation.Id, _actor, _observer, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(DokployInstallationStatus.Succeeded, installation.Status);
        Assert.Equal(new string('a', 64), installation.ScriptSha256);
        Assert.Contains("Dokploy kuruldu", installation.Output);
        await _provider.Received(1).RunInstallScriptAsync(_context, Arg.Is<DokployInstallPlan>(p => !p.Elevate && p.UseBash), Arg.Any<IDokployInstallObserver>(), Arg.Any<CancellationToken>());
        await _repository.Received(1).AddAsync(
            Arg.Is<DokployInstance>(i => i.BaseUrl == BaseUrl && i.InstallationId == installation.Id && i.Status == DokployStatus.Running && i.Version == "v0.25.3"),
            Arg.Any<CancellationToken>());
        await _observer.Received(1).OnStageAsync(DokployInstallStage.Completed, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _auditLog.Received(1).LogAsync(
            Arg.Is<AuditEntry>(e => e.Action == DokployAuditActions.InstallComplete && e.IsSuccess && e.UserIdOverride == _actor.UserId && e.IpAddressOverride == _actor.IpAddress),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failed_script_marks_installation_failed()
    {
        var installation = RunningInstallation();
        _repository.GetInstallationAsync(installation.Id, Arg.Any<CancellationToken>()).Returns(installation);
        _provider.RunInstallScriptAsync(_context, Arg.Any<DokployInstallPlan>(), Arg.Any<IDokployInstallObserver>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<DokployScriptResult>.Success(new DokployScriptResult { ExitCode = 1 }));

        var result = await _service.RunInstallationAsync(installation.Id, _actor, _observer, Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal(DokployInstallationStatus.Failed, installation.Status);
        Assert.Equal(1, installation.ExitCode);
        Assert.Contains("çıkış kodu 1", installation.FailureReason);
        await _provider.DidNotReceiveWithAnyArgs().IsLocallyHealthyAsync(default!, default, Ct);
        await _observer.Received(1).OnStageAsync(DokployInstallStage.Failed, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await AssertAuditedAsync(DokployAuditActions.InstallComplete, false);
    }

    [Fact]
    public async Task Cancelled_run_marks_installation_interrupted()
    {
        var installation = RunningInstallation();
        _repository.GetInstallationAsync(installation.Id, Arg.Any<CancellationToken>()).Returns(installation);
        using var cancellation = new CancellationTokenSource();
        _provider.RunInstallScriptAsync(_context, Arg.Any<DokployInstallPlan>(), Arg.Any<IDokployInstallObserver>(), Arg.Any<CancellationToken>())
            .Returns<Task<ServiceResult<DokployScriptResult>>>(_ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });

        var result = await _service.RunInstallationAsync(installation.Id, _actor, _observer, cancellation.Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(DokployInstallationStatus.Interrupted, installation.Status);
        Assert.NotNull(installation.CompletedAt);
    }

    [Fact]
    public async Task Overview_registers_externally_installed_dokploy()
    {
        _provider.GetStatusAsync(_context, 3000, Arg.Any<CancellationToken>()).Returns(ServiceResult<DokployHostStatusDto>.Success(InstalledHost()));

        var result = await _service.GetOverviewAsync(_serverId, Ct);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data!.Instance);
        Assert.Equal(DokployStatus.Running, result.Data.Instance!.Status);
        Assert.False(result.Data.Instance.InstalledByPanel);
        await _repository.Received(1).AddAsync(Arg.Is<DokployInstance>(i => i.BaseUrl == BaseUrl), Arg.Any<CancellationToken>());
        await AssertAuditedAsync(DokployAuditActions.Detected, true);
    }

    [Fact]
    public async Task Overview_without_dokploy_does_not_create_instance()
    {
        _provider.GetStatusAsync(_context, 3000, Arg.Any<CancellationToken>())
            .Returns(ServiceResult<DokployHostStatusDto>.Success(new DokployHostStatusDto { DockerAvailable = true }));

        var result = await _service.GetOverviewAsync(_serverId, Ct);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Data!.Instance);
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!, Ct);
    }

    [Fact]
    public async Task Rejected_api_key_is_reported_on_api_key_field()
    {
        _apiClient.GetVersionAsync(BaseUrl, "bad-key", Arg.Any<CancellationToken>())
            .Returns(ServiceResult<string>.Failure("API anahtarı geçersiz veya yetkisiz.", ServiceErrorType.Forbidden));

        var result = await _service.SaveSettingsAsync(_serverId, new DokploySettingsDto { BaseUrl = BaseUrl + "/", ApiKey = "bad-key" }, Ct);

        Assert.Equal(ServiceErrorType.Validation, result.ErrorType);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(DokploySettingsDto.ApiKey));
        await _repository.DidNotReceiveWithAnyArgs().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Verified_api_key_is_stored_encrypted()
    {
        var instance = new DokployInstance { ServerId = _serverId, BaseUrl = BaseUrl };
        _repository.GetByServerIdAsync(_serverId, Arg.Any<CancellationToken>()).Returns(instance);
        _apiClient.GetVersionAsync(BaseUrl, "good-key", Arg.Any<CancellationToken>()).Returns(ServiceResult<string>.Success("v0.25.3"));

        var result = await _service.SaveSettingsAsync(_serverId, new DokploySettingsDto { BaseUrl = BaseUrl, ApiKey = "good-key" }, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(_protector.Protect("good-key"), instance.EncryptedApiKey);
        await _auditLog.Received(1).LogAsync(
            Arg.Is<AuditEntry>(e => e.Action == DokployAuditActions.SettingsUpdate && !e.Details!.Contains("good-key")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Settings_can_be_read_without_a_remote_connection()
    {
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(new DokployInstance
        {
            ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = "encrypted"
        });
        var saved = await _service.GetSavedInstanceAsync(_serverId, Ct);

        Assert.NotNull(saved);
        Assert.Equal(BaseUrl, saved.BaseUrl);
        Assert.Equal(3000, saved.Port);
        Assert.True(saved.HasApiKey);
        await _connectionProvider.DidNotReceiveWithAnyArgs().GetAsync(default, Ct);
    }

    [Fact]
    public async Task Blank_key_preserves_the_saved_key_for_the_same_address()
    {
        var instance = new DokployInstance { ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = "saved" };
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(instance);

        var result = await _service.SaveSettingsAsync(_serverId, new DokploySettingsDto { BaseUrl = BaseUrl + "/", ApiKey = " " }, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal("saved", instance.EncryptedApiKey);
        Assert.Equal(BaseUrl, instance.BaseUrl);
    }

    [Fact]
    public async Task A_saved_key_is_not_reused_at_a_different_address()
    {
        var instance = new DokployInstance { ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = "saved" };
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(instance);

        var result = await _service.SaveSettingsAsync(_serverId, new DokploySettingsDto { BaseUrl = "https://panel.example.com" }, Ct);

        Assert.Equal(ServiceErrorType.Validation, result.ErrorType);
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(DokploySettingsDto.ApiKey));
        Assert.Equal(BaseUrl, instance.BaseUrl);
        Assert.Equal("saved", instance.EncryptedApiKey);
        await _repository.DidNotReceiveWithAnyArgs().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Changing_the_address_resets_old_health_data_and_accepts_a_verified_key()
    {
        const string address = "https://panel.example.com:3443";
        var instance = new DokployInstance
        {
            ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = "old", Version = "old",
            Status = DokployStatus.Running, LastHealthCheckAt = DateTime.UtcNow, LastResponseTimeMs = 25
        };
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(instance);
        _apiClient.GetVersionAsync(address, "new-key", Ct).Returns(ServiceResult<string>.Success("v0.25.3"));

        var result = await _service.SaveSettingsAsync(_serverId, new DokploySettingsDto { BaseUrl = address, ApiKey = "new-key" }, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(address, instance.BaseUrl);
        Assert.Equal(_protector.Protect("new-key"), instance.EncryptedApiKey);
        Assert.Equal(DokployStatus.Unknown, instance.Status);
        Assert.Null(instance.LastHealthCheckAt);
        Assert.Null(instance.LastResponseTimeMs);
        Assert.Null(instance.Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keeps_project_list_when_ssh_unavailable_or_docker_permission_missing(bool canViewDocker)
    {
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(new DokployInstance
        {
            ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = _protector.Protect("key")
        });
        _apiClient.GetProjectsAsync(BaseUrl, "key", Ct).Returns(ServiceResult<IReadOnlyList<DokployProjectDto>>.Success(
            [new DokployProjectDto { Workloads = [new DokployWorkloadDto { Name = "api", Kind = "applications" }] }]));
        _connectionProvider.GetAsync(_serverId, Ct).Returns(ServiceResult<ServerConnection>.Failure("SSH"));

        var result = await _service.GetProjectsAsync(_serverId, canViewDocker, Ct);

        Assert.True(result.IsSuccess);
        Assert.Null(Assert.Single(result.Data!.Projects).MemoryBytes);
        Assert.Contains(canViewDocker ? "SSH" : "izni", result.Data.MemoryNotice);
        await _connectionProvider.Received(canViewDocker ? 1 : 0).GetAsync(_serverId, Ct);
        await _inspector.DidNotReceiveWithAnyArgs().GetContainerUsageAsync(default!, Ct);
    }

    [Fact]
    public async Task Monitoring_only_queries_listed_apps_and_reuses_names_but_not_metrics()
    {
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(new DokployInstance
        {
            ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = _protector.Protect("key")
        });
        var app = new DokployWorkloadDto { Name = "Web", Kind = "applications", AppName = "web-abc" };
        _apiClient.GetProjectsAsync(BaseUrl, "key", Ct).Returns(ServiceResult<IReadOnlyList<DokployProjectDto>>.Success(
            [new DokployProjectDto { Workloads = [app] }]));
        _apiClient.GetMonitoringAsync(BaseUrl, "key", "web-abc", Ct)
            .Returns(ServiceResult<DokployMonitoringDto>.Success(new([], [new(new DateTimeOffset(2026, 10, 3, 12, 0, 0, TimeSpan.Zero), 12, 100)], [], [])));

        Assert.Equal(ServiceErrorType.NotFound, (await _service.GetMonitoringAsync(_serverId, "other", Ct)).ErrorType);
        Assert.True((await _service.GetMonitoringAsync(_serverId, "web-abc", Ct)).IsSuccess);
        Assert.True((await _service.GetMonitoringAsync(_serverId, "web-abc", Ct)).IsSuccess);
        await _apiClient.Received(1).GetProjectsAsync(BaseUrl, "key", Ct);
        await _apiClient.DidNotReceive().GetMonitoringAsync(BaseUrl, "key", "other", Ct);
        await _apiClient.Received(2).GetMonitoringAsync(BaseUrl, "key", "web-abc", Ct);
    }

    [Fact]
    public async Task Stale_monitoring_uses_only_current_matching_containers()
    {
        _repository.GetByServerIdAsync(_serverId, Ct).Returns(new DokployInstance
        {
            ServerId = _serverId, BaseUrl = BaseUrl, EncryptedApiKey = _protector.Protect("key")
        });
        var app = new DokployWorkloadDto { Name = "Web", Kind = "applications", AppName = "web-abc" };
        _apiClient.GetProjectsAsync(BaseUrl, "key", Ct).Returns(ServiceResult<IReadOnlyList<DokployProjectDto>>.Success(
            [new DokployProjectDto { Workloads = [app] }]));
        _apiClient.GetMonitoringAsync(BaseUrl, "key", "web-abc", Ct)
            .Returns(ServiceResult<DokployMonitoringDto>.Success(new([], [new(DateTimeOffset.UnixEpoch, 4, 100)], [], [])));
        _inspector.GetContainerUsageAsync(_context, Ct).Returns(ServiceResult<IReadOnlyList<ContainerUsageFact>>.Success([
            new(new DockerContainerStatsDto { Name = "web-abc.1.x", MemoryUsageBytes = 24, MemoryLimitBytes = 120 }, new Dictionary<string, string>()),
            new(new DockerContainerStatsDto { Name = "web-other", MemoryUsageBytes = 12 }, new Dictionary<string, string>())
        ]));
        _repository.GetRecentMetricsAsync(_serverId, Arg.Any<string[]>(), Arg.Any<DateTime>(), Ct).Returns([]);

        var result = await _service.GetMonitoringAsync(_serverId, "web-abc", Ct);

        Assert.True(result.Data!.FromDocker);
        Assert.Equal(24, Assert.Single(result.Data.Memory).Value);
        Assert.Equal(120, result.Data.Memory[0].Secondary);
    }

    [Fact]
    public async Task Projects_require_api_key()
    {
        _repository.GetByServerIdAsync(_serverId, Arg.Any<CancellationToken>()).Returns(new DokployInstance { ServerId = _serverId, BaseUrl = BaseUrl });

        var result = await _service.GetProjectsAsync(_serverId, true, Ct);

        Assert.Equal(ServiceErrorType.Validation, result.ErrorType);
        await _apiClient.DidNotReceiveWithAnyArgs().GetProjectsAsync(default!, default!, Ct);
    }
}
