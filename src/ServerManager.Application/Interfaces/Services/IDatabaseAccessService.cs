using ServerManager.Application.Common;
using ServerManager.Application.DatabaseAccess;

namespace ServerManager.Application.Interfaces.Services;

/// <summary>Veritabanı kullanıcı kısayolları (listele, ekle, parola yenile, girişi kapat/aç).</summary>
public interface IDatabaseAccessService
{
    /// <summary>
    /// Girdiyi doğrular, sunucuda (veya container'da) çalıştırır ve değişiklik yapan kısayolları audit'e yazar.
    /// Yönetici parolası ve üretilen parola hiçbir yerde saklanmaz; üretilen parola yalnızca sonuçta bir kez döner.
    /// </summary>
    Task<ServiceResult<DatabaseAccessResult>> ExecuteAsync(DatabaseAccessRequest request, CancellationToken cancellationToken = default);
}
