using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ServerManager.Plugin.DevOps.Dokploy.Integration;

namespace ServerManager.Plugin.DevOps.Dokploy.Tests.Integration;

public class DokployApiClientTests
{
    [Fact]
    public async Task Resolves_only_incomplete_projects_and_merges_details_by_kind_and_id()
    {
        const string summary = """
            [{"projectId":"p&x","name":"A","environments":[{"name":"prod",
              "applications":[{"applicationId":"a","name":"web"}],"redis":[{"redisId":"r"}]}],
              "applications":[{"applicationId":"a","name":"web"}]},
             {"projectId":"b","name":"B","compose":[{"composeId":"c","appName":"known"}]}]
            """;
        const string detail = """
            {"projectId":"p&x","environments":[{"name":"prod",
              "redis":[{"redisId":"r","name":"Cache","appName":"cache-abc","databasePassword":"secret"}],
              "applications":[{"applicationId":"unlisted","name":"private"},{"applicationId":"a","appName":"web-abc","env":"secret"}]}]}
            """;
        using var handler = new ResponseHandler(summary, detail);
        using var http = new HttpClient(handler);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(DokployApiClient.HttpClientName).Returns(http);
        var client = new DokployApiClient(factory, NullLogger<DokployApiClient>.Instance);
        var result = await client.GetProjectsAsync("https://example.test", "sample", TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(["/api/project.all", "/api/project.one?projectId=p%26x"], handler.Requests);
        var items = result.Data![0].Workloads;
        Assert.Equal(2, items.Count);
        Assert.Equal("prod", items[0].Environment);
        Assert.Equal("web-abc", items[0].AppName);
        Assert.Equal("Cache", items[1].Name);
        Assert.Equal("cache-abc", items[1].AppName);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result.Data));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"projectId":"other","applications":[{"applicationId":"a","appName":"wrong"}]}""")]
    public void Invalid_or_unrelated_details_leave_summary_intact(string body)
    {
        var project = Assert.Single(DokployProjectParser.Parse("""
            [{"projectId":"p","applications":[{"applicationId":"a","name":"existing"}]}]
            """)!);
        DokployProjectParser.ApplyDetails(project, body);
        var item = Assert.Single(project.Workloads);
        Assert.Equal("existing", item.Name);
        Assert.Null(item.AppName);
    }

    private sealed class ResponseHandler(string summary, string detail) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Requests.Count == 1 ? summary : detail)
            });
        }
    }
}
