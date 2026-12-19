using Microsoft.Extensions.Logging;
using ServerManager.Application.Auditing;
using ServerManager.Application.Common;
using ServerManager.Application.DatabaseAccess;
using ServerManager.Application.DTOs.AuditLogs;
using ServerManager.Application.DTOs.Ssh;
using ServerManager.Application.Interfaces.Services;
using ServerManager.Application.Interfaces.Ssh;
using ServerManager.Domain.Enums;

namespace ServerManager.Infrastructure.DatabaseAccess;

/// <summary>
/// Kısayolları sunucuda çalıştırır. Güvenlik kuralları:
/// <list type="bullet">
/// <item>Girdiler dar kalıplarla doğrulanır; adlar SQL'de ayrıca tırnaklanır.</item>
/// <item>Yeni parola panelde kriptografik olarak üretilir, yalnızca yanıtta bir kez döner; veritabanına, loga ve audit'e yazılmaz.</item>
/// <item>Parolalar ve SQL stdin ile gider (komut satırında/process listesinde görünmez); PostgreSQL'e SCRAM doğrulayıcısı gönderilir.</item>
/// <item>Sunucudan dönen her metinden parolalar maskelenir.</item>
/// <item>Değişiklik yapan her kısayol (başarılı ya da değil) audit'e yazılır.</item>
/// </list>
/// </summary>
public sealed class DatabaseAccessService : IDatabaseAccessService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private const int MaxErrorLength = 500;

    private readonly IServerConnectionProvider _connectionProvider;
    private readonly IRemoteCommandRunner _runner;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<DatabaseAccessService> _logger;

    public DatabaseAccessService(
        IServerConnectionProvider connectionProvider,
        IRemoteCommandRunner runner,
        IAuditLogService auditLogService,
        ILogger<DatabaseAccessService> logger)
    {
        _connectionProvider = connectionProvider;
        _runner = runner;
        _auditLogService = auditLogService;
        _logger = logger;
    }

    public async Task<ServiceResult<DatabaseAccessResult>> ExecuteAsync(DatabaseAccessRequest request, CancellationToken cancellationToken = default)
    {
        request = Normalize(request);
        var error = DatabaseAccessRules.Validate(request);
        if (error is not null)
            return ServiceResult<DatabaseAccessResult>.Failure(error);

        var connection = await _connectionProvider.GetAsync(request.ServerId, cancellationToken);
        if (!connection.IsSuccess || connection.Data is null)
            return ServiceResult<DatabaseAccessResult>.Failure(connection.Message ?? "Sunucuya bağlanılamadı.", connection.ErrorType);

        var password = DatabaseAccessRules.GeneratesPassword(request.Shortcut) ? DatabasePasswordGenerator.Generate() : null;
        var verifier = password is not null && request.Engine == BackupDatabaseEngine.PostgreSql ? PostgresScram.CreateVerifier(password) : null;
        var script = DatabaseAccessSql.Build(request, password, verifier);
        var secrets = new[] { request.AdminPassword, password, verifier };

        var command = new RemoteCommand(
            DatabaseAccessCommands.Command(request, script),
            Timeout,
            Elevate: true,
            StandardInput: DatabaseAccessCommands.StandardInput(request, script));

        var run = await _runner.RunAsync(connection.Data.Context,
            async (executor, ct) => ServiceResult<RemoteCommandOutput>.Success(await executor.ExecuteAsync(command, ct)),
            cancellationToken);

        var result = Interpret(request, run, password, secrets);
        if (DatabaseAccessRules.ChangesState(request))
            await AuditAsync(request, connection.Data.ServerName, result, cancellationToken);

        if (!result.IsSuccess)
            _logger.LogWarning("Veritabanı kısayolu başarısız. Server: {ServerId}, Shortcut: {Shortcut}, Engine: {Engine}, Error: {Error}",
                request.ServerId, request.Shortcut, request.Engine, result.Message);
        return result;
    }

    internal static ServiceResult<DatabaseAccessResult> Interpret(
        DatabaseAccessRequest request, ServiceResult<RemoteCommandOutput> run, string? password, IReadOnlyCollection<string?> secrets)
    {
        if (!run.IsSuccess || run.Data is null)
            return ServiceResult<DatabaseAccessResult>.Failure(Redact(run.Message ?? "Sunucuya bağlanılamadı.", secrets), run.ErrorType);

        var output = run.Data;
        if (output.TimedOut)
            return ServiceResult<DatabaseAccessResult>.Failure("Veritabanı zamanında yanıt vermedi.");

        var stdout = Redact(output.Stdout, secrets);
        if (output.ExitCode != 0)
            return ServiceResult<DatabaseAccessResult>.Failure(TranslateError(request, output.ExitCode, Redact(output.Stderr, secrets), stdout));

        if (request.Shortcut == DatabaseShortcut.ListLogins)
        {
            var logins = DatabaseAccessSql.ParseLogins(stdout);
            return ServiceResult<DatabaseAccessResult>.Success(
                new DatabaseAccessResult { Logins = logins, Message = $"{logins.Count} kullanıcı listelendi." });
        }

        if (!stdout.Contains(DatabaseAccessSql.OkMarker, StringComparison.Ordinal))
            return ServiceResult<DatabaseAccessResult>.Failure("Veritabanı işlemi doğrulanamadı; işlem tamamlanmamış olabilir. Kullanıcı listesini kontrol edin.");

        if (request.Shortcut == DatabaseShortcut.MemoryLimit)
        {
            var memory = DatabaseAccessSql.ParseMemory(stdout);
            if (memory is null)
                return ServiceResult<DatabaseAccessResult>.Failure("SQL Server bellek durumu okunamadı.");
            var memoryMessage = request.MaxMemoryMegabytes is { } applied
                ? $"SQL Server bellek sınırı {applied} MB olarak ayarlandı. Yeniden başlatma gerekmez; SQL Server fazla belleği kademeli olarak bırakır."
                : memory.IsUnlimited
                    ? "SQL Server'ın bellek sınırı yok (max server memory varsayılan)."
                    : $"SQL Server bellek sınırı: {memory.MaxServerMemory} MB.";
            return ServiceResult<DatabaseAccessResult>.Success(new DatabaseAccessResult { Message = memoryMessage, Memory = memory }, memoryMessage);
        }

        var message = request.Shortcut switch
        {
            DatabaseShortcut.CreateUser => $"'{request.TargetUser}' kullanıcısı '{request.DatabaseName}' veritabanında {DatabaseAccessRules.DisplayName(request.AccessLevel).ToLowerInvariant()} yetkisiyle oluşturuldu.",
            DatabaseShortcut.ResetPassword => $"'{request.TargetUser}' kullanıcısının parolası yenilendi. Bu parolayı kullanan uygulamaları güncelleyin.",
            DatabaseShortcut.DisableLogin => $"'{request.TargetUser}' girişi kapatıldı. Kullanıcı silinmedi; gerektiğinde yeniden açabilirsiniz.",
            DatabaseShortcut.EnableLogin => $"'{request.TargetUser}' girişi açıldı.",
            _ => "İşlem tamamlandı."
        };
        return ServiceResult<DatabaseAccessResult>.Success(new DatabaseAccessResult
        {
            Message = message,
            TargetUser = request.TargetUser,
            GeneratedPassword = password
        }, message);
    }

    internal static string TranslateError(DatabaseAccessRequest request, int? exitCode, string stderr, string stdout)
    {
        if (exitCode == DatabaseAccessCommands.ToolMissingExitCode)
            return $"Veritabanı istemcisi bulunamadı: {Truncate(stderr)}. Container adının doğru olduğundan emin olun.";

        var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        if (text.Contains("No such container", StringComparison.OrdinalIgnoreCase))
            return "Container bulunamadı. Adını Docker sekmesinden kontrol edin.";
        if (text.Contains("Login failed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("password authentication failed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Access denied for user", StringComparison.OrdinalIgnoreCase))
            return "Yönetici kullanıcı adı veya parolası hatalı ya da bu hesabın girişi kapalı.";
        if (text.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
            || text.Contains("do not have permission", StringComparison.OrdinalIgnoreCase)
            || text.Contains("command denied", StringComparison.OrdinalIgnoreCase))
            return "Yönetici hesabının bu işlem için yetkisi yok.";
        if (text.Contains("password does not meet", StringComparison.OrdinalIgnoreCase))
            return "Sunucunun parola politikası üretilen parolayı kabul etmedi.";

        var detail = Truncate(text.Trim());
        return string.IsNullOrEmpty(detail)
            ? $"{DatabaseAccessRules.DisplayName(request.Shortcut)} başarısız oldu (çıkış kodu {exitCode})."
            : $"{DatabaseAccessRules.DisplayName(request.Shortcut)} başarısız oldu: {detail}";
    }

    internal static string Redact(string text, IEnumerable<string?> secrets)
    {
        foreach (var secret in secrets.Where(s => !string.IsNullOrEmpty(s)).OrderByDescending(s => s!.Length))
            text = text.Replace(secret!, "***", StringComparison.Ordinal);
        return text;
    }

    private static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength] + "…";

    private static DatabaseAccessRequest Normalize(DatabaseAccessRequest request) => request with
    {
        ContainerName = string.IsNullOrWhiteSpace(request.ContainerName) ? null : request.ContainerName.Trim(),
        AdminUser = request.AdminUser.Trim(),
        TargetUser = request.Shortcut == DatabaseShortcut.ListLogins ? null : request.TargetUser?.Trim(),
        TargetHost = string.IsNullOrWhiteSpace(request.TargetHost) ? null : request.TargetHost.Trim(),
        DatabaseName = request.Shortcut == DatabaseShortcut.CreateUser ? request.DatabaseName?.Trim() : null,
        MaxMemoryMegabytes = request.Shortcut == DatabaseShortcut.MemoryLimit ? request.MaxMemoryMegabytes : null
    };

    /// <summary>Audit'e parola yazılmaz; yalnızca kim, hangi sunucuda, hangi hesaba, ne yaptı.</summary>
    private Task AuditAsync(DatabaseAccessRequest request, string serverName, ServiceResult<DatabaseAccessResult> result, CancellationToken cancellationToken)
    {
        var action = request.Shortcut switch
        {
            DatabaseShortcut.CreateUser => AuditActions.DatabaseUserCreate,
            DatabaseShortcut.ResetPassword => AuditActions.DatabasePasswordReset,
            DatabaseShortcut.DisableLogin => AuditActions.DatabaseLoginDisable,
            DatabaseShortcut.MemoryLimit => AuditActions.DatabaseMemoryLimit,
            _ => AuditActions.DatabaseLoginEnable
        };
        var target = request.Engine == BackupDatabaseEngine.MySql ? $"{request.TargetUser}@{DatabaseAccessRules.MySqlHost(request)}" : request.TargetUser;
        var details =
            $"Motor: {DatabaseAccessRules.DisplayName(request.Engine)}; Container: {request.ContainerName ?? "(sunucu)"}; " +
            (request.Shortcut == DatabaseShortcut.MemoryLimit ? $"max server memory: {request.MaxMemoryMegabytes} MB" : $"Kullanıcı: {target}") +
            $"; Yönetici: {request.AdminUser}" +
            (request.Shortcut == DatabaseShortcut.CreateUser ? $"; Veritabanı: {request.DatabaseName}; Yetki: {DatabaseAccessRules.DisplayName(request.AccessLevel)}" : string.Empty) +
            (result.IsSuccess ? string.Empty : $"; Hata: {result.Message}");

        return _auditLogService.LogAsync(new AuditEntry(action, AuditEntityTypes.Server, request.ServerId.ToString(), serverName, details, result.IsSuccess),
            cancellationToken);
    }
}
