using ServerManager.Application.Security;
using ServerManager.Domain.Enums;
using ServerManager.Infrastructure.Security;

namespace ServerManager.Application.Tests.Security;

/// <summary>
/// Gerçek bir Dokploy sunucusunda görülen açıklar: Redis'in 63790'a taşınması, MSSQL'in Swarm ingress ile 1433'ten
/// açılması (ss listesinde görünmez) ve panelin 3000 portundan düz HTTP ile açık kalması.
/// </summary>
public class DockerExposureTests
{
    private static SecurityFacts Facts(params PublishedPort[] ports) => new()
    {
        IsRoot = true,
        PortsAvailable = true,
        Ports = [new ListeningPort { Protocol = "tcp", Address = "0.0.0.0", Port = 443, Exposure = PortExposure.AllInterfaces }],
        Firewall = new FirewallFacts { Tools = [new FirewallTool { Name = "ufw", Active = true }] },
        Docker = new DockerFacts { Installed = true, Accessible = true, PublishedPorts = ports }
    };

    [Fact]
    public void Flags_database_published_on_a_renumbered_host_port()
    {
        var report = SecurityAnalyzer.Analyze(Facts(new PublishedPort("redis-abc.1.x7k2", "0.0.0.0", 63790, 6379, "tcp")));

        var finding = Assert.Single(report.Findings, f => f.Key == "docker.exposed.redis-abc.63790.tcp");
        Assert.Equal(SecurityCheckStatus.Critical, finding.Status);
        Assert.Contains("koruma sağlamaz", finding.Detail);
        Assert.DoesNotContain(report.Findings, f => f.Key == "ports.risky");
    }

    [Fact]
    public void Flags_swarm_ingress_port_invisible_to_ss_with_publish_rm_fix()
    {
        var report = SecurityAnalyzer.Analyze(Facts(new PublishedPort("mssql-iokfme", "*", 1433, 1433, "tcp", Ingress: true)));

        var finding = Assert.Single(report.Findings, f => f.Key == "docker.exposed.mssql-iokfme.1433.tcp");
        Assert.Equal(SecurityCheckStatus.Critical, finding.Status);
        Assert.Contains("Swarm", finding.Detail);
        Assert.Equal("docker service update --detach --publish-rm published=1433,target=1433 mssql-iokfme", finding.FixCommand);
    }

    [Fact]
    public void Does_not_duplicate_port_already_reported_by_socket_scan()
    {
        var facts = Facts(new PublishedPort("cache", "0.0.0.0", 6379, 6379, "tcp"));
        facts = new SecurityFacts
        {
            IsRoot = true,
            PortsAvailable = true,
            Ports = [new ListeningPort { Protocol = "tcp", Address = "0.0.0.0", Port = 6379, Process = "docker-proxy", Exposure = PortExposure.AllInterfaces }],
            Firewall = facts.Firewall,
            Docker = facts.Docker
        };

        var report = SecurityAnalyzer.Analyze(facts);

        Assert.Single(report.Findings, f => f.Key == "ports.6379.tcp");
        Assert.DoesNotContain(report.Findings, f => f.Key.StartsWith("docker.exposed.", StringComparison.Ordinal));
    }

    [Fact]
    public void Loopback_bound_database_is_not_flagged()
    {
        var report = SecurityAnalyzer.Analyze(Facts(new PublishedPort("db", "127.0.0.1", 14340, 1433, "tcp")));

        Assert.DoesNotContain(report.Findings, f => f.Key.StartsWith("docker.exposed.", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Key == "docker.published");
    }

    [Fact]
    public void Warns_about_dokploy_panel_on_plain_http_port()
    {
        var report = SecurityAnalyzer.Analyze(Facts(new PublishedPort("dokploy.1.nq3f8", "0.0.0.0", 3000, 3000, "tcp")));

        var finding = Assert.Single(report.Findings, f => f.Key == "docker.dokploy-panel");
        Assert.Equal(SecurityCheckStatus.Warning, finding.Status);
        Assert.Equal("docker service update --detach --publish-rm published=3000,target=3000,mode=host dokploy", finding.FixCommand);
    }

    [Theory]
    [InlineData("dokploy-traefik")]
    [InlineData("my-app")]
    public void Other_services_on_port_3000_are_not_the_dokploy_panel(string name)
    {
        var report = SecurityAnalyzer.Analyze(Facts(new PublishedPort(name, "0.0.0.0", 3000, 3000, "tcp")));

        Assert.DoesNotContain(report.Findings, f => f.Key == "docker.dokploy-panel");
    }

    [Fact]
    public void Parser_reads_swarm_service_ports_as_ingress()
    {
        var docker = SecurityFactsParser.ParseDocker(
        [
            "installed=1",
            "access=1",
            "ctr=dokploy.1.nq3f8|0.0.0.0:3000->3000/tcp, [::]:3000->3000/tcp",
            "svc=mssql-iokfme|*:1433->1433/tcp",
            "svc=redis-abc|*:63790->6379/tcp, *:8080->80/tcp"
        ]);

        Assert.Contains(docker.PublishedPorts, p => p is { Container: "mssql-iokfme", HostAddress: "*", HostPort: 1433, ContainerPort: 1433, Ingress: true });
        Assert.Contains(docker.PublishedPorts, p => p is { Container: "redis-abc", HostPort: 63790, ContainerPort: 6379, Ingress: true });
        Assert.Contains(docker.PublishedPorts, p => p is { Container: "dokploy.1.nq3f8", HostPort: 3000, Ingress: false, ServiceName: "dokploy" });
        Assert.All(docker.PublishedPorts, p => Assert.True(p.IsOpenToNetwork));
    }

    [Fact]
    public void Scan_script_lists_swarm_services() =>
        Assert.Contains("docker service ls", SecurityScanScript.Command);
}
