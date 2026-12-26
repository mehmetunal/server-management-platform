using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ServerManager.Application.DTOs.Monitoring;
using ServerManager.Application.Monitoring;
using ServerManager.Domain.Entities;
using ServerManager.Infrastructure.Persistence;
using ServerManager.Infrastructure.Repositories;

namespace ServerManager.Application.Tests.Monitoring;

public sealed class DesktopDatabaseTests
{
    [Fact]
    public async Task Sqlite_MetricsHistoryAndMaintenance()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite("Data Source=:memory:;Foreign Keys=True").Options);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);

        var server = new Server { Name = "test" };
        db.Servers.Add(server);
        var id = server.Id;
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddHours(1);
        var metrics = new ServerMetricRepository(db, NullLogger<ServerMetricRepository>.Instance);
        var history = new ResourceHistoryRepository(db);
        for (var i = 1; i <= 2; i++)
        {
            var time = start.AddMinutes(i);
            await metrics.AddMetricAsync(new ServerMetric { ServerId = id, CollectedAt = time, CpuUsagePercent = i }, ct);
            await metrics.UpsertSnapshotAsync(id, new SystemMetricsSnapshot { CpuThreads = i }, time, ct);
            await history.AddSamplesAsync([new ContainerMetricSample
            {
                ServerId = id, ContainerName = "app", CollectedAt = time, CpuPercent = i, MemoryUsageBytes = i * 100
            }], ct);
            await history.AddProcessSnapshotAsync(new ProcessSnapshot { ServerId = id, CollectedAt = time }, ct);
            await history.UpsertReclaimableAsync(new ServerReclaimableSpace { ServerId = id, ScannedAt = time, ReclaimableBytes = i }, ct);
            db.Deployments.Add(new Deployment { ProjectId = id, StartedAt = time, CompletedAt = time, Log = new string('x', 200) });
        }

        var session = new TerminalSessionLog { Id = Guid.NewGuid(), ServerId = id, StartedAt = start, EndedAt = start };
        db.TerminalSessions.Add(session);
        db.TerminalCommands.Add(new TerminalCommandLog { SessionId = session.Id, CommandText = "date" });
        await db.SaveChangesAsync(ct);
        Assert.Equal(2, (await metrics.GetSnapshotAsync(id, ct))?.Snapshot.CpuThreads);
        Assert.Equal(2, (await db.ServerReclaimableSpace.SingleAsync(ct)).ReclaimableBytes);
        Assert.Equal(1, await metrics.AggregateHourlyAsync(end, ct));
        Assert.Equal(0, await metrics.AggregateHourlyAsync(end, ct));
        Assert.Equal(1, await history.AggregateHourlyAsync(end, ct));
        Assert.Equal(0, await history.AggregateHourlyAsync(end, ct));
        Assert.Equal(1.5, Assert.Single(await metrics.GetRawSeriesAsync(id, start, 3600, ct)).CpuUsagePercent);
        Assert.Equal(1.5, Assert.Single(await metrics.GetHourlySeriesAsync(null, start, 3600, ct)).CpuUsagePercent);
        Assert.Single(await history.GetProcessSnapshotsAsync(id, start, end, 1, ct));
        foreach (var hourly in new[] { false, true })
        {
            Assert.Single(await history.GetSeriesAsync(id, start, end, 3600, hourly, ct));
            Assert.Single(await history.GetContainerSummariesAsync(id, start, end, hourly, ct));
        }

        foreach (var target in Enum.GetValues<RetentionTarget>())
        {
            var expected = target is RetentionTarget.RawMetrics or RetentionTarget.DeploymentLogs
                or RetentionTarget.TerminalSessions or RetentionTarget.ContainerMetrics or RetentionTarget.ProcessSnapshots;
            Assert.Equal(expected ? 1 : 0, await RetentionDeleter.DeleteExpiredAsync(db, target, end, 1, ct));
        }
        Assert.Equal(start.AddMinutes(2), (await db.ServerMetrics.SingleAsync(ct)).CollectedAt);
        Assert.Empty(await db.TerminalCommands.ToListAsync(ct));
        Assert.Equal(1, await db.Deployments.CountAsync(d => d.Log == RetentionOptions.TrimmedLogMarker, ct));
    }
}
