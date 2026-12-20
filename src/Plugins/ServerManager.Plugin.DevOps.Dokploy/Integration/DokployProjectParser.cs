using System.Globalization;
using System.Text.Json;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;

namespace ServerManager.Plugin.DevOps.Dokploy.Integration;

/// <summary>
/// project.all yanıtını özetler. Yanıt veritabanı parolaları ve ortam değişkenleri içerir;
/// yalnızca listede ve container eşlemesinde kullanılan alanlar okunur.
/// </summary>
internal static class DokployProjectParser
{
    private static readonly string[] ResourceKeys = ["applications", "compose", "postgres", "mysql", "mariadb", "mongo", "redis", "libsql"];

    public static IReadOnlyList<DokployProjectDto>? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            var projects = new List<DokployProjectDto>();
            foreach (var project in document.RootElement.EnumerateArray())
            {
                if (project.ValueKind != JsonValueKind.Object)
                    continue;

                var workloads = ReadWorkloads(project, out var environmentCount);
                projects.Add(new DokployProjectDto
                {
                    Id = GetString(project, "projectId") ?? string.Empty,
                    Name = GetString(project, "name") ?? "(adsız)",
                    Description = NullIfEmpty(GetString(project, "description")),
                    CreatedAt = ParseDate(GetString(project, "createdAt")),
                    EnvironmentCount = environmentCount,
                    Workloads = workloads
                });
            }

            return projects.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>getDokployVersion yanıtı sürüme göre düz metin ("v0.25.3") ya da nesne olabilir.</summary>
    public static string? ParseVersion(string body)
    {
        var trimmed = body.Trim();
        if (trimmed.Length == 0)
            return null;

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            var version = root.ValueKind switch
            {
                JsonValueKind.String => root.GetString(),
                JsonValueKind.Object => GetString(root, "version") ?? GetString(root, "currentVersion"),
                _ => null
            };
            return NullIfEmpty(version)?.Trim();
        }
        catch (JsonException)
        {
            return trimmed.Length <= 64 && !trimmed.Contains('<') ? trimmed : null;
        }
    }

    // project.all bazı sürümlerde yalnızca kimlikleri döndürür. project.one içinden
    // yalnızca listede bulunan servislere ait adları al, diğer alanları taşımadan bırak.
    public static void ApplyDetails(DokployProjectDto project, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || GetString(root, "projectId") != project.Id)
                return;

            var details = ReadWorkloads(root, out _).Where(w => w.Id is not null).ToDictionary(w => (w.Kind, w.Id));
            foreach (var item in project.Workloads)
            {
                if (item.Id is null || !details.TryGetValue((item.Kind, item.Id), out var detail))
                    continue;
                item.AppName ??= detail.AppName;
                item.IsIdle |= detail.IsIdle;
                if (item.Name == "(adsız)")
                    item.Name = detail.Name;
            }
        }
        catch (JsonException)
        {
            // Ayrıntı yanıtı bozuksa mevcut proje özeti kullanılabilir.
        }
    }

    private static List<DokployWorkloadDto> ReadWorkloads(JsonElement project, out int environmentCount)
    {
        var environments = project.TryGetProperty("environments", out var envs) && envs.ValueKind == JsonValueKind.Array
            ? envs.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList()
            : [];

        // Eski sürümlerde kaynaklar doğrudan projede, yenilerde ortamların altındadır.
        var workloads = new List<DokployWorkloadDto>();
        var seen = new HashSet<(string Kind, string Id)>();
        foreach (var environment in environments)
            AddWorkloads(environment, GetString(environment, "name"), workloads, seen);
        AddWorkloads(project, null, workloads, seen);

        environmentCount = environments.Count;
        return workloads;
    }

    private static void AddWorkloads(JsonElement scope, string? environment, List<DokployWorkloadDto> workloads,
        HashSet<(string Kind, string Id)> seen)
    {
        foreach (var kind in ResourceKeys)
        {
            if (!scope.TryGetProperty(kind, out var items) || items.ValueKind != JsonValueKind.Array)
                continue;

            var idKey = kind == "applications" ? "applicationId" : kind + "Id";
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                var id = NullIfEmpty(GetString(item, idKey));
                if (id is not null && !seen.Add((kind, id)))
                    continue;

                var appName = NullIfEmpty(GetString(item, "appName"));
                workloads.Add(new DokployWorkloadDto
                {
                    Id = id,
                    Name = NullIfEmpty(GetString(item, "name")) ?? appName ?? "(adsız)",
                    Kind = kind,
                    Environment = NullIfEmpty(environment),
                    IsIdle = GetString(item, "applicationStatus") == "idle",
                    AppName = appName
                });
            }
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTime? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.UtcDateTime : null;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
