using ServerManager.Application.Common;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;

namespace ServerManager.Plugin.DevOps.Dokploy.Services;

public interface IDokployApiClient
{
    /// <summary>Kimlik doğrulama gerektirmeyen /api/health uç noktasını panelden çağırır.</summary>
    Task<DokployHttpProbeResult> ProbeHealthAsync(string baseUrl, CancellationToken cancellationToken = default);

    Task<ServiceResult<string>> GetVersionAsync(string baseUrl, string apiKey, CancellationToken cancellationToken = default);

    Task<ServiceResult<DokployMonitoringDto>> GetMonitoringAsync(string baseUrl, string apiKey, string appName, CancellationToken cancellationToken = default);

    Task<ServiceResult<IReadOnlyList<DokployProjectDto>>> GetProjectsAsync(string baseUrl, string apiKey, CancellationToken cancellationToken = default);
}
