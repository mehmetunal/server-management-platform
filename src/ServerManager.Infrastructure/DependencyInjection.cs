using ServerManager.Infrastructure.DatabaseAccess;
using ServerManager.Application.Cloud;
using ServerManager.Application.Interfaces.Commands;
using ServerManager.Infrastructure.Commands;
using FluentMigrator.Runner;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServerManager.Application.Alerting;
using ServerManager.Application.ApiKeys;
using ServerManager.Application.Authorization;
using ServerManager.Application.Backups;
using ServerManager.Application.Deployments;
using ServerManager.Application.Interfaces.Backups;
using ServerManager.Infrastructure.Backups;
using ServerManager.Application.Docker;
using ServerManager.Application.Files;
using ServerManager.Application.Plugins;
using ServerManager.Application.Terminal;
using ServerManager.Application.Interfaces.Deployments;
using ServerManager.Application.Interfaces.Docker;
using ServerManager.Application.Interfaces.ManagedServices;
using ServerManager.Application.ManagedServices;
using ServerManager.Application.Interfaces.Files;
using ServerManager.Application.Interfaces;
using ServerManager.Application.Interfaces.Monitoring;
using ServerManager.Application.Interfaces.Repositories;
using ServerManager.Application.Monitoring;
using ServerManager.Application.Security;
using ServerManager.Application.Interfaces.Security;
using ServerManager.Application.Interfaces.ServerSystem;
using ServerManager.Application.Interfaces.Services;
using ServerManager.Application.Interfaces.Ssh;
using ServerManager.Application.Validators.Users;
using ServerManager.Infrastructure.Deployments;
using ServerManager.Infrastructure.Docker;
using ServerManager.Infrastructure.ManagedServices;
using ServerManager.Infrastructure.Files;
using ServerManager.Infrastructure.Identity;
using ServerManager.Infrastructure.Monitoring;
using ServerManager.Infrastructure.Persistence;
using ServerManager.Infrastructure.Plugins;
using ServerManager.Infrastructure.Repositories;
using ServerManager.Infrastructure.Security;
using ServerManager.Infrastructure.ServerSystem;
using ServerManager.Infrastructure.Ssh;

namespace ServerManager.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool desktop = false)
    {
        var connectionString = GetConnectionString(configuration);

        services.AddDbContext<ApplicationDbContext>(options =>
        {
            if (desktop)
                options.UseSqlite(connectionString);
            else
                options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(3));
        });

        services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
            {
                options.Password.RequiredLength = UserPasswordRules.MinimumLength;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = false;
                options.User.RequireUniqueEmail = true;
                options.Lockout.AllowedForNewUsers = true;
                // Kaynak (hesap + IP) bazında artan bekleme LoginAttemptThrottle'dadır; Identity kilidi yalnızca dağıtık
                // saldırıya karşı son savunmadır. Eşik düşük olursa herkes birkaç denemeyle başkasının hesabını kilitleyebilir.
                options.Lockout.MaxFailedAccessAttempts = LoginAttemptThrottle.LockoutThreshold;
                options.Lockout.DefaultLockoutTimeSpan = LoginAttemptThrottle.LockoutDuration;
                options.SignIn.RequireConfirmedAccount = false;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddErrorDescriber<TurkishIdentityErrorDescriber>()
            .AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>()
            .AddDefaultTokenProviders();

        // Anahtarlar veritabanında tutulur; yeniden başlatma veya birden fazla örnek cookie/antiforgery/2FA belirteçlerini geçersiz kılmaz.
        services.AddDataProtection()
            .SetApplicationName("MagServerManager")
            .PersistKeysToDbContext<ApplicationDbContext>();

        services.AddMemoryCache();
        services.AddSingleton<LoginAttemptThrottle>();

        if (desktop)
        {
            services.AddSingleton<IPluginMigrator, DesktopPluginMigrator>();
        }
        else
        {
            services.AddFluentMigratorCore()
                .ConfigureRunner(rb => rb
                    .AddSqlServer()
                    .WithGlobalConnectionString(connectionString)
                    .ScanIn(typeof(DependencyInjection).Assembly).For.Migrations())
                .AddLogging(lb => lb.AddFluentMigratorConsole());

            services.AddSingleton<IPluginMigrator>(provider =>
                new FluentPluginMigrator(connectionString, provider.GetRequiredService<ILoggerFactory>()));
        }

        services.AddOptions<SecurityOptions>()
            .Bind(configuration.GetSection(SecurityOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SecurityOptions>, SecurityOptionsValidator>();
        services.Configure<SshOptions>(configuration.GetSection(SshOptions.SectionName));
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));
        services.Configure<MonitoringOptions>(configuration.GetSection(MonitoringOptions.SectionName));
        services.Configure<DockerOptions>(configuration.GetSection(DockerOptions.SectionName));
        services.Configure<TerminalOptions>(configuration.GetSection(TerminalOptions.SectionName));
        services.Configure<FileManagerOptions>(configuration.GetSection(FileManagerOptions.SectionName));
        services.Configure<PluginOptions>(configuration.GetSection(PluginOptions.SectionName));
        services.Configure<DeploymentOptions>(configuration.GetSection(DeploymentOptions.SectionName));
        services.Configure<AlertingOptions>(configuration.GetSection(AlertingOptions.SectionName));
        services.Configure<BackupOptions>(configuration.GetSection(BackupOptions.SectionName));
        services.Configure<SecurityScanOptions>(configuration.GetSection(SecurityScanOptions.SectionName));
        services.Configure<CloudOptions>(configuration.GetSection(CloudOptions.SectionName));
        services.Configure<RetentionOptions>(configuration.GetSection(RetentionOptions.SectionName));
        services.Configure<ManagedServiceOptions>(configuration.GetSection(ManagedServiceOptions.SectionName));

        services.AddHttpClient(UptimeProbe.HttpClientName, UptimeProbe.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(UptimeProbe.CreateHandler);
        services.AddSingleton<IUptimeProbe, UptimeProbe>();
        services.AddSingleton<ISslCertificateProbe, TlsCertificateProbe>();

        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddSingleton<IAuditChainSigner, HmacAuditChainSigner>();
        services.AddSingleton<ISshConnectionTester, SshNetConnectionTester>();
        services.AddSingleton<IMetricsCollector, SshMetricsCollector>();
        services.AddSingleton<IAgentReportParser, AgentReportParser>();
        services.AddScoped<IDatabaseInfoReader, DatabaseInfoReader>();
        services.AddSingleton<IRemoteCommandRunner, SshRemoteCommandRunner>();
        services.AddSingleton<ITerminalSessionFactory, SshTerminalSessionFactory>();
        services.AddSingleton<IDockerClient, SshDockerClient>();
        services.AddSingleton<IRemoteFileSystem, SftpRemoteFileSystem>();
        services.AddSingleton<IDeploymentProvider, SshDeploymentProvider>();
        services.AddSingleton<IBackupSourceRunner, SshBackupSourceRunner>();
        services.AddSingleton<IBackupStorageProvider, LocalBackupStorageProvider>();
        services.AddSingleton<ISecurityScanner, SshSecurityScanner>();
        services.AddScoped<IDatabaseAccessService, DatabaseAccessService>();
        services.AddSingleton<IServerSystemInspector, SshServerSystemInspector>();
        services.AddSingleton<IServerCleanupInspector, SshServerCleanupInspector>();
        services.AddSingleton<IResourceUsageInspector, SshResourceUsageInspector>();
        services.AddSingleton<IResourceHistoryInspector, SshResourceHistoryInspector>();

        services.AddScoped<IServerRepository, ServerRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IServerMetricRepository, ServerMetricRepository>();
        services.AddScoped<IResourceHistoryRepository, ResourceHistoryRepository>();
        services.AddScoped<ITerminalLogRepository, TerminalLogRepository>();
        services.AddScoped<IPluginRepository, PluginRepository>();
        services.AddScoped<IDeploymentRepository, DeploymentRepository>();
        services.AddScoped<IDeploymentDomainRepository, DeploymentDomainRepository>();
        services.AddScoped<IAlertRepository, AlertRepository>();
        services.AddScoped<IUptimeRepository, UptimeRepository>();
        services.AddScoped<ISslCertificateRepository, SslCertificateRepository>();
        services.AddScoped<IBackupRepository, BackupRepository>();
        services.AddScoped<ISecurityScanRepository, SecurityScanRepository>();
        services.AddScoped<IServerGroupRepository, ServerGroupRepository>();
        services.AddScoped<ICommandRunRepository, CommandRunRepository>();
        services.AddScoped<IServerTemplateRepository, ServerTemplateRepository>();
        services.AddScoped<ICloudAccountRepository, CloudAccountRepository>();
        services.AddScoped<IPanelSettingRepository, PanelSettingRepository>();
        services.AddScoped<IServerScriptExecutor, SshServerScriptExecutor>();

        // Servisler (tek tıkla Docker servisleri)
        services.AddSingleton<IManagedServiceProvider, SshManagedServiceProvider>();
        services.AddScoped<IManagedServiceRepository, ManagedServiceRepository>();
        services.AddScoped<IProjectServiceLinkRepository, ProjectServiceLinkRepository>();

        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IdentitySeeder>();
        services.AddScoped<IPermissionSeeder>(provider => provider.GetRequiredService<IdentitySeeder>());

        // Roller ve API anahtarları
        services.Configure<ApiKeyOptions>(configuration.GetSection(ApiKeyOptions.SectionName));
        services.AddSingleton<IPermissionCatalog>(provider => new PermissionCatalog(
            provider.GetServices<IPermissionProvider>(), provider.GetService<IPluginCatalog>()));
        services.AddScoped<IRoleManagementService, RoleManagementService>();
        services.AddScoped<IApiKeyService, ApiKeyService>();

        return services;
    }

    public static async Task InitializeDatabaseAsync(this IServiceProvider services, IConfiguration configuration)
    {
        using var scope = services.CreateScope();
        var logger = scope.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("DatabaseInitialization");

        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database;
        if (database.IsSqlite())
        {
            // SQLite şeması, paketle birlikte gelen eklentilerin EF yapılandırmalarını da içerir.
            await database.EnsureCreatedAsync();
        }
        else
        {
            if (configuration.GetValue("Database:AutoCreate", false))
                await DatabaseBootstrapper.EnsureDatabaseExistsAsync(GetConnectionString(configuration), logger);

            var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
            try
            {
                runner.MigrateUp();
                logger.LogInformation("FluentMigrator MigrateUp tamamlandı.");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "FluentMigrator hatası");
                throw;
            }
        }

        var seeder = scope.ServiceProvider.GetRequiredService<IdentitySeeder>();
        await seeder.SeedAsync();

        await scope.ServiceProvider.GetRequiredService<IAuditLogService>().EnsureChainAnchorAsync();

        await scope.ServiceProvider.GetRequiredService<IPanelSettingsService>().ApplyStoredAsync();
        await scope.ServiceProvider.GetRequiredService<IPluginService>().InitializeAsync();
    }

    private static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:DefaultConnection tanımlı değil. user-secrets veya ortam değişkeni (ConnectionStrings__DefaultConnection) ile verin.");

        return connectionString;
    }
}
