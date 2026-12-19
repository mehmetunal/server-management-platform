namespace ServerManager.Application.Security;

/// <param name="Container">Container adı; Swarm servisinde servis adı.</param>
/// <param name="Ingress">Docker Swarm ingress (yönlendirme ağı) ile yayınlanan port. Bu portlar iptables/IPVS ile
/// yönlendirilir; ss/netstat listesinde dinlenen soket olarak görünmez.</param>
public sealed record PublishedPort(string Container, string HostAddress, int HostPort, int ContainerPort, string Protocol, bool Ingress = false)
{
    /// <summary>Tüm ağ arayüzlerinde (0.0.0.0, ::, Swarm'da *) yayınlanıyorsa true.</summary>
    public bool IsOpenToNetwork => HostAddress is "0.0.0.0" or "::" or "" or "*";

    /// <summary>Swarm görev container'ı (servis.1.xyz) için servis adı; aksi halde container adı.</summary>
    public string ServiceName
    {
        get
        {
            var parts = Container.Split('.');
            return parts.Length == 3 && int.TryParse(parts[1], out _) ? parts[0] : Container;
        }
    }
}
