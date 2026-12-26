using System.Reflection;
using ServerManager.Application.Plugins;

namespace ServerManager.Infrastructure.Plugins;

// Paketle gelen eklentilerin tabloları ApplicationDbContext tarafından oluşturulur.
// Yalnızca SQL Server migration'ı olan harici eklentileri sessizce etkinleştirmeyelim.
internal sealed class DesktopPluginMigrator : IPluginMigrator
{
    public void MigrateUp(Assembly assembly)
    {
        if (FluentPluginMigrator.HasMigrations(assembly)
            && assembly.GetName().Name is not ("ServerManager.Plugin.DevOps.Dokploy" or "ServerManager.Plugin.Git.GitHub"))
            throw new NotSupportedException("Bu eklentinin masaüstü veritabanı desteği yok.");
    }
}
