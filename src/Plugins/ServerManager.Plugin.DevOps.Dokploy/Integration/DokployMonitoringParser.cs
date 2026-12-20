using System.Globalization;
using System.Text.Json;
using ServerManager.Infrastructure.Docker;
using ServerManager.Plugin.DevOps.Dokploy.DTOs;

namespace ServerManager.Plugin.DevOps.Dokploy.Integration;

internal static class DokployMonitoringParser
{
    public static DokployMonitoringDto? Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            return new(Read(root, "cpu"), Read(root, "memory"), Read(root, "block"), Read(root, "network"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<DokployMetricPoint> Read(JsonElement root, string key)
    {
        var points = new List<DokployMetricPoint>();
        if (!root.TryGetProperty(key, out var series) || series.ValueKind != JsonValueKind.Array)
            return points;

        foreach (var item in series.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("time", out var timestamp)
                || timestamp.ValueKind != JsonValueKind.String || !timestamp.TryGetDateTimeOffset(out var time)
                || !item.TryGetProperty("value", out var value))
                continue;

            (double? first, double? second) = key switch
            {
                "cpu" => (Number(value.ToString().TrimEnd('%')), null),
                "memory" => (DockerValueParser.ParseSize(Field(value, "used")), DockerValueParser.ParseSize(Field(value, "total"))),
                "block" => (Number(Field(value, "readMb")), Number(Field(value, "writeMb"))),
                _ => (Number(Field(value, "inputMb")), Number(Field(value, "outputMb")))
            };
            if (first is >= 0 && (key is "cpu" or "memory" || second.HasValue))
                points.Add(new(time, first.Value, second));
        }

        // Uzun bir veri kesintisinin iki ucunu kesintisiz bir çizgiyle birleştirmeyin.
        var recent = points.OrderBy(p => p.Time).TakeLast(240).ToList();
        for (var i = recent.Count - 1; i > 0; i--)
        {
            if (recent[i].Time - recent[i - 1].Time > TimeSpan.FromMinutes(2))
                return recent.GetRange(i, recent.Count - i);
        }
        return recent;
    }

    private static string? Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field.ToString() : null;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
            ? value : null;
}
