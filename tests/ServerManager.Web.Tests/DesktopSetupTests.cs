using System.Net;
using ServerManager.Web.Tests.Infrastructure;

namespace ServerManager.Web.Tests;

[Collection(WebCollection.Name)]
public sealed class DesktopSetupTests(ServerManagerWebFactory factory)
{
    [Fact]
    public async Task Web_host_does_not_expose_desktop_setup()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateTestClient();
        using var page = await client.GetAsync("/DesktopSetup", ct);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);

        var token = await client.GetAntiforgeryTokenAsync("/Account/Login", ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/DesktopSetup");
        request.Headers.Add(HttpClientAuthExtensions.AntiforgeryHeader, token);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
