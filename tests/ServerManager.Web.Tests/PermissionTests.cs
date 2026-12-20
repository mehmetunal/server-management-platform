using System.Net;
using ServerManager.Application.Authorization;
using ServerManager.Web.Tests.Infrastructure;

namespace ServerManager.Web.Tests;

[Collection(WebCollection.Name)]
public sealed class PermissionTests(ServerManagerWebFactory factory)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Dashboard_shows_only_permitted_details(bool servers, bool audit)
    {
        using var client = factory.CreateTestClient();
        var permissions = new List<string> { Permissions.DashboardView };
        if (servers) permissions.Add(Permissions.ServerView);
        if (audit) permissions.Add(Permissions.AuditView);
        var email = await factory.CreateUserWithPermissionsAsync(permissions.ToArray());
        var ct = TestContext.Current.CancellationToken;
        await client.LoginAsync(email, ServerManagerWebFactory.DefaultUserPassword, ct);

        var html = await client.GetStringAsync("/Dashboard", ct);
        Assert.Equal(servers, html.Contains("Son eklenen sunucular", StringComparison.Ordinal));
        Assert.Equal(audit, html.Contains("Son sistem olayları", StringComparison.Ordinal));
        Assert.Contains("data-metric-chart=", html);

        var live = await client.GetStringAsync("/Dashboard/Live", ct);
        Assert.Contains("healthyServers", live);
        Assert.Contains("maintenanceServers", live);
        Assert.DoesNotContain("recentServers", live);
        Assert.DoesNotContain("recentEvents", live);
    }

    [Theory]
    [InlineData("/Users")]
    [InlineData("/AuditLogs")]
    [InlineData("/Settings")]
    public async Task Viewer_without_permission_is_redirected_to_access_denied(string path)
    {
        using var client = factory.CreateTestClient();
        var email = await factory.CreateUserAsync(Roles.Viewer);
        await client.LoginAsync(email, ServerManagerWebFactory.DefaultUserPassword, TestContext.Current.CancellationToken);

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/AccessDenied", response.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Viewer_without_permission_gets_403_for_ajax_request()
    {
        using var client = factory.CreateTestClient();
        var email = await factory.CreateUserAsync(Roles.Viewer);
        await client.LoginAsync(email, ServerManagerWebFactory.DefaultUserPassword, TestContext.Current.CancellationToken);
        using var request = HttpClientAuthExtensions.JsonGet("/Users");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Viewer_can_open_pages_it_has_permission_for()
    {
        using var client = factory.CreateTestClient();
        var email = await factory.CreateUserAsync(Roles.Viewer);
        await client.LoginAsync(email, ServerManagerWebFactory.DefaultUserPassword, TestContext.Current.CancellationToken);

        using var response = await client.GetAsync("/Servers", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SuperAdmin_can_open_user_management()
    {
        using var client = factory.CreateTestClient();
        await client.LoginAsync(ServerManagerWebFactory.AdminEmail, ServerManagerWebFactory.AdminPassword, TestContext.Current.CancellationToken);

        using var response = await client.GetAsync("/Users", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
