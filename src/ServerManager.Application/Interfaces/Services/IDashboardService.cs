using ServerManager.Application.DTOs.Dashboard;

namespace ServerManager.Application.Interfaces.Services;

public interface IDashboardService
{
    Task<DashboardSummaryDto> GetSummaryAsync(bool includeServers, bool includeEvents, CancellationToken cancellationToken = default);
}
