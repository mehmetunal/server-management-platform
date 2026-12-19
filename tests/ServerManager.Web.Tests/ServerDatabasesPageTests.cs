using System.Net;
using Microsoft.Extensions.DependencyInjection;
using ServerManager.Application.Authorization;
using ServerManager.Domain.Entities;
using ServerManager.Infrastructure.Persistence;
using ServerManager.Web.Tests.Infrastructure;

namespace ServerManager.Web.Tests;

/// <summary>Veritabanı kısayolları sayfası: yetki, önbellek ve parolanın sayfaya geri yazılmaması.</summary>
[Collection(WebCollection.Name)]
public sealed class ServerDatabasesPageTests(ServerManagerWebFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> SeedServerAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var server = new Server { Name = "db-" + Guid.NewGuid().ToString("N")[..8], Hostname = "db", IpAddress = "203.0.113.40", Username = "deploy" };
        db.Servers.Add(server);
        await db.SaveChangesAsync(Ct);
        return server.Id;
    }

    [Theory]
    [InlineData(Roles.Viewer)]
    [InlineData(Roles.Operator)]
    [InlineData(Roles.Admin)]
    public async Task Only_super_admin_has_database_shortcuts_by_default(string role)
    {
        var serverId = await SeedServerAsync();
        using var client = factory.CreateTestClient();
        await client.LoginAsync(await factory.CreateUserAsync(role), ServerManagerWebFactory.DefaultUserPassword, Ct);

        using var response = await client.GetAsync($"/ServerDatabases/Index/{serverId}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/AccessDenied", response.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Anonymous_user_is_sent_to_login()
    {
        using var client = factory.CreateTestClient();

        using var response = await client.GetAsync($"/ServerDatabases/Index/{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Password_in_query_string_is_never_echoed_into_the_page()
    {
        var serverId = await SeedServerAsync();
        using var client = factory.CreateTestClient();
        await client.LoginAsync(ServerManagerWebFactory.AdminEmail, ServerManagerWebFactory.AdminPassword, Ct);

        using var response = await client.GetAsync(
            $"/ServerDatabases/Index/{serverId}?Shortcut=ResetPassword&AdminUser=mehmet_admin&AdminPassword=Leaky-Query-Secret-1&TargetUser=app_tavla", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Leaky-Query-Secret-1", html);
        Assert.Contains("value=\"mehmet_admin\"", html);
        Assert.Contains("name=\"Confirm\"", html);
    }

    [Fact]
    public async Task Post_is_not_cached_and_never_echoes_admin_password()
    {
        var serverId = await SeedServerAsync();
        using var client = factory.CreateTestClient();
        await client.LoginAsync(ServerManagerWebFactory.AdminEmail, ServerManagerWebFactory.AdminPassword, Ct);
        var token = await client.GetAntiforgeryTokenAsync($"/ServerDatabases/Index/{serverId}", Ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerDatabases/Execute/{serverId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Shortcut"] = "CreateUser",
                ["Engine"] = "SqlServer",
                ["AdminUser"] = "mehmet_admin",
                ["AdminPassword"] = "Posted-Admin-Secret-1",
                // Geçersiz ad: sunucuya hiç gidilmeden doğrulamada reddedilir.
                ["TargetUser"] = "x]; DROP LOGIN sa; --",
                ["DatabaseName"] = "game_tavla"
            })
        };
        request.Headers.Add(HttpClientAuthExtensions.AntiforgeryHeader, token);
        using var response = await client.SendAsync(request, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.DoesNotContain("Posted-Admin-Secret-1", html);
        Assert.Contains("Kullanıcı adı geçersiz", html);
    }

    [Fact]
    public async Task Memory_limit_shortcut_is_sql_server_only_and_prefills_the_recommendation()
    {
        var serverId = await SeedServerAsync();
        using var client = factory.CreateTestClient();
        await client.LoginAsync(ServerManagerWebFactory.AdminEmail, ServerManagerWebFactory.AdminPassword, Ct);

        using var response = await client.GetAsync(
            $"/ServerDatabases/Index/{serverId}?Shortcut=MemoryLimit&Engine=PostgreSql&ContainerName=mssql-iokfme&MaxMemoryMegabytes=4608", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("value=\"4608\"", html);
        Assert.Contains("value=\"SqlServer\"", html);
        Assert.DoesNotContain("value=\"PostgreSql\"", html);
        Assert.Contains("name=\"Confirm\"", html);
    }

    [Fact]
    public async Task Setting_memory_limit_without_confirmation_is_refused_before_reaching_the_server()
    {
        var serverId = await SeedServerAsync();
        using var client = factory.CreateTestClient();
        await client.LoginAsync(ServerManagerWebFactory.AdminEmail, ServerManagerWebFactory.AdminPassword, Ct);
        var token = await client.GetAntiforgeryTokenAsync($"/ServerDatabases/Index/{serverId}", Ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerDatabases/Execute/{serverId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Shortcut"] = "MemoryLimit",
                ["Engine"] = "SqlServer",
                ["AdminUser"] = "mehmet_admin",
                ["AdminPassword"] = "Posted-Admin-Secret-2",
                ["MaxMemoryMegabytes"] = "4608"
            })
        };
        request.Headers.Add(HttpClientAuthExtensions.AntiforgeryHeader, token);
        using var response = await client.SendAsync(request, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("onay kutusunu", html);
        Assert.DoesNotContain("Posted-Admin-Secret-2", html);
    }
}
