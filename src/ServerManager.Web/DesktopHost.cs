using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ServerManager.Web;

// Masaüstü başlatıcısı ile iletişim yalnızca alt sürecin standart giriş/çıkış boruları üzerinden yürür.
internal sealed class DesktopHost(string token)
{
    public static DesktopHost Configure(WebApplicationBuilder builder)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
            throw new InvalidOperationException("Masaüstü başlatıcısı gerekli.");

        var secret = Console.ReadLine();
        if (secret is null || secret.Length != 64 || !secret.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Geçersiz masaüstü oturumu.");

        var config = builder.Configuration;
        config.Sources.Clear();
        config.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
        config["ConnectionStrings:DefaultConnection"] = "Data Source=mag.db;Foreign Keys=True";
        config["Security:MasterKey"] = Console.ReadLine() ?? throw new InvalidOperationException("Anahtar eksik.");
        config["Backup:LocalRootPath"] = Path.GetFullPath("backups");
        config["AllowedHosts"] = "127.0.0.1";
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        return new DesktopHost(secret);
    }

    public void Protect(WebApplication app)
    {
        var expected = Encoding.ASCII.GetBytes(token);
        app.Use(async (context, next) =>
        {
            var headers = context.Request.Headers;
            var supplied = headers["X-Mag-Desktop"].ToString();
            headers.Remove("X-Mag-Desktop");
            if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(supplied)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
    }

    public static async Task RunAsync(WebApplication app)
    {
        await app.StartAsync();
        Console.WriteLine($"MAG_READY {app.Urls.Single()}");
        // Pencere kapandığında veya üst süreç beklenmedik biçimde sonlandığında EOF gelir.
        var shutdown = app.WaitForShutdownAsync();
        if (await Task.WhenAny(shutdown, Task.Run(Console.ReadLine)) != shutdown)
            app.Lifetime.StopApplication();
        await shutdown;
        await app.DisposeAsync();
    }
}
