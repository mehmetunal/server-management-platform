using System.ComponentModel.DataAnnotations;
using ServerManager.Application.DatabaseAccess;
using ServerManager.Domain.Enums;
using ServerManager.Web.Framework.Servers;

namespace ServerManager.Web.Models;

/// <summary>Kısayol formu. Yönetici parolası yanıtta forma geri yazılmaz.</summary>
public sealed class DatabaseShortcutForm
{
    public DatabaseShortcut Shortcut { get; set; } = DatabaseShortcut.ListLogins;

    public BackupDatabaseEngine Engine { get; set; } = BackupDatabaseEngine.SqlServer;

    [StringLength(128)]
    public string? ContainerName { get; set; }

    [StringLength(64)]
    public string AdminUser { get; set; } = string.Empty;

    [StringLength(DatabaseAccessRules.MaxPasswordLength)]
    [DataType(DataType.Password)]
    public string AdminPassword { get; set; } = string.Empty;

    [StringLength(64)]
    public string? TargetUser { get; set; }

    [StringLength(255)]
    public string? TargetHost { get; set; }

    [StringLength(128)]
    public string? DatabaseName { get; set; }

    public DatabaseAccessLevel AccessLevel { get; set; } = DatabaseAccessLevel.ReadWrite;

    /// <summary>SQL Server bellek sınırı (MB); boşsa yalnızca mevcut durum okunur.</summary>
    [Range(DatabaseAccessRules.MinSqlServerMemoryMegabytes, DatabaseAccessRules.MaxSqlServerMemoryMegabytes)]
    public int? MaxMemoryMegabytes { get; set; }

    /// <summary>Parola yenileme ve girişi kapatma geri alınması zor işlemlerdir; açık onay istenir.</summary>
    public bool Confirm { get; set; }

    public static bool NeedsConfirmation(DatabaseShortcut shortcut) =>
        shortcut is DatabaseShortcut.ResetPassword or DatabaseShortcut.DisableLogin;

    /// <summary>Bu gönderim onay ister mi: parola yenileme, girişi kapatma ve değer verilmiş bellek sınırı.</summary>
    public bool RequiresConfirmation =>
        NeedsConfirmation(Shortcut) || (Shortcut == DatabaseShortcut.MemoryLimit && MaxMemoryMegabytes is not null);

    public DatabaseAccessRequest ToRequest(Guid serverId) => new()
    {
        ServerId = serverId,
        Shortcut = Shortcut,
        Engine = Engine,
        ContainerName = ContainerName,
        AdminUser = AdminUser ?? string.Empty,
        AdminPassword = AdminPassword ?? string.Empty,
        TargetUser = TargetUser,
        TargetHost = TargetHost,
        DatabaseName = DatabaseName,
        AccessLevel = AccessLevel,
        MaxMemoryMegabytes = MaxMemoryMegabytes
    };
}

public sealed class ServerDatabasesPageViewModel
{
    public required ServerPageViewModel Page { get; init; }

    public required DatabaseShortcutForm Form { get; init; }

    public DatabaseAccessResult? Result { get; init; }

    public string? Error { get; init; }
}
