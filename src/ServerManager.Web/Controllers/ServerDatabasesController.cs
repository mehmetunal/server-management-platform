using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ServerManager.Application.Authorization;
using ServerManager.Application.Common;
using ServerManager.Application.DatabaseAccess;
using ServerManager.Application.Interfaces.Services;
using ServerManager.Application.Monitoring;
using ServerManager.Domain.Enums;
using ServerManager.Web.Framework.Authorization;
using ServerManager.Web.Framework.Servers;
using ServerManager.Web.Models;
using ServerManager.Web.RateLimiting;

namespace ServerManager.Web.Controllers;

/// <summary>
/// Sunucu "Veritabanları" sekmesi: kullanıcı listeleme, ekleme, parola yenileme, girişi kapatma/açma kısayolları.
/// Yanıtlar önbelleğe alınmaz (üretilen parola içerebilir); yönetici parolası forma geri yazılmaz.
/// </summary>
[HasPermission(Permissions.DatabaseUsers)]
public class ServerDatabasesController : Controller
{
    private readonly IDatabaseAccessService _databaseAccess;
    private readonly ServerPageBuilder _pageBuilder;

    public ServerDatabasesController(IDatabaseAccessService databaseAccess, ServerPageBuilder pageBuilder)
    {
        _databaseAccess = databaseAccess;
        _pageBuilder = pageBuilder;
    }

    /// <summary>Kısayol kartları ve liste satırlarındaki bağlantılar formu sorgu dizesiyle doldurur (parola hariç).</summary>
    [HttpGet]
    public async Task<IActionResult> Index(Guid id, [FromQuery] DatabaseShortcutForm form, CancellationToken cancellationToken)
    {
        var page = await _pageBuilder.BuildAsync(id, ServerPageViewModel.DatabasesTab, MetricRange.OneHour, cancellationToken);
        if (page is null)
            return NotFound();

        // Parola sorgu dizesinden asla kabul edilmez (tarayıcı geçmişi, proxy logları).
        form.AdminPassword = string.Empty;
        form.Confirm = false;
        if (!Enum.IsDefined(form.Shortcut))
            form.Shortcut = DatabaseShortcut.ListLogins;
        if (form.Shortcut == DatabaseShortcut.MemoryLimit)
            form.Engine = BackupDatabaseEngine.SqlServer;
        ModelState.Clear();
        return View(new ServerDatabasesPageViewModel { Page = page, Form = form });
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.SystemAction)]
    public async Task<IActionResult> Execute(Guid id, [FromForm] DatabaseShortcutForm form, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";

        var page = await _pageBuilder.BuildAsync(id, ServerPageViewModel.DatabasesTab, MetricRange.OneHour, cancellationToken);
        if (page is null)
            return NotFound();

        ServiceResult<DatabaseAccessResult>? result = null;
        string? error = null;
        if (!ModelState.IsValid)
            error = "Form alanları geçersiz.";
        else if (form.RequiresConfirmation && !form.Confirm)
            error = "Bu işlem bağlı uygulamaları etkileyebilir; devam etmek için onay kutusunu işaretleyin.";
        else
        {
            result = await _databaseAccess.ExecuteAsync(form.ToRequest(id), cancellationToken);
            if (result.ErrorType == ServiceErrorType.NotFound)
                return NotFound();
            if (!result.IsSuccess)
                error = result.Message;
        }

        // Yönetici parolası ve onay hiçbir koşulda forma geri yazılmaz.
        form.AdminPassword = string.Empty;
        form.Confirm = false;
        ModelState.Remove(nameof(DatabaseShortcutForm.AdminPassword));
        ModelState.Remove(nameof(DatabaseShortcutForm.Confirm));

        return View(nameof(Index), new ServerDatabasesPageViewModel
        {
            Page = page,
            Form = form,
            Result = result is { IsSuccess: true } ? result.Data : null,
            Error = error
        });
    }
}
