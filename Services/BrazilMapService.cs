using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using CompetPorto.Web.Models;

namespace CompetPorto.Web.Services;

public sealed class BrazilMapService
{
    private readonly List<BrazilStateShape> _states;
    private readonly (double MinLon, double MaxLon, double MinLat, double MaxLat) _bounds;

    public BrazilMapService(string geoJsonPath)
    {
        if (!File.Exists(geoJsonPath))
        {
            throw new FileNotFoundException("GeoJSON do mapa do Brasil nao encontrado.", geoJsonPath);
        }

        (_states, _bounds) = LoadStates(geoJsonPath);
    }

    public string BuildColoredMapSvg(IReadOnlyDictionary<string, StateSummary> summaryByState, int width = 980, int height = 920)
    {
        const int padding = 24;
        var scaleX = (width - (2d * padding)) / (_bounds.MaxLon - _bounds.MinLon);
        var scaleY = (height - (2d * padding)) / (_bounds.MaxLat - _bounds.MinLat);
        var scale = Math.Min(scaleX, scaleY);

        var drawWidth = (_bounds.MaxLon - _bounds.MinLon) * scale;
        var drawHeight = (_bounds.MaxLat - _bounds.MinLat) * scale;
        var offsetX = padding + ((width - (2d * padding) - drawWidth) / 2d);
        var offsetY = padding + ((height - (2d * padding) - drawHeight) / 2d);

        var builder = new StringBuilder();
        builder.Append($"<svg viewBox=\"0 0 {width} {height}\" role=\"img\" aria-label=\"Mapa de competitividade por estado\">");
        builder.Append("<rect x=\"0\" y=\"0\" width=\"100%\" height=\"100%\" fill=\"#f5f7f3\"/>");
        builder.Append("<g id=\"map-content\">");

        foreach (var state in _states)
        {
            summaryByState.TryGetValue(state.Uf, out var summary);
            var score = summary?.AdvantageIndex;
            var fill = score is null ? "#d4d4d4" : ColorByScore(score.Value);
            var winner = summary?.DominantRoute ?? "Sem dados";
            var indexValue = summary?.AdvantageIndex.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
            var containers = summary?.TotalContainers.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
            var title = summary is null
                ? $"{state.Uf} - Sem dados na planilha"
                : $"{state.Uf} ({state.Name}) | Imetame: {summary.ImetameWinningCities}/{summary.TotalCities} cidades | Indice: {summary.AdvantageIndex:P1}";

            var pathData = BuildPath(state.Rings, _bounds, scale, offsetX, offsetY);
            builder.Append($"<path class=\"map-feature\" data-kind=\"uf\" data-uf=\"{Escape(state.Uf)}\" data-name=\"{Escape(state.Name)}\" data-winner=\"{Escape(winner)}\" data-diff=\"{Escape(indexValue)}\" data-containers=\"{Escape(containers)}\" d=\"{pathData}\" fill=\"{fill}\" stroke=\"#ffffff\" stroke-width=\"1.2\" fill-rule=\"evenodd\">");
            builder.Append($"<title>{SecurityElement.Escape(title)}</title>");
            builder.Append("</path>");
        }

        builder.Append("</g>");
        builder.Append("</svg>");
        return builder.ToString();
    }

    private static string BuildPath(
        IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>> rings,
        (double MinLon, double MaxLon, double MinLat, double MaxLat) bounds,
        double scale,
        double offsetX,
        double offsetY)
    {
        var builder = new StringBuilder();
        foreach (var ring in rings)
        {
            if (ring.Count < 3)
            {
                continue;
            }

            var first = ring[0];
            var firstX = offsetX + ((first.Lon - bounds.MinLon) * scale);
            var firstY = offsetY + ((bounds.MaxLat - first.Lat) * scale);
            builder.Append("M");
            builder.Append(firstX.ToString("0.###", CultureInfo.InvariantCulture));
            builder.Append(" ");
            builder.Append(firstY.ToString("0.###", CultureInfo.InvariantCulture));

            for (var index = 1; index < ring.Count; index++)
            {
                var point = ring[index];
                var x = offsetX + ((point.Lon - bounds.MinLon) * scale);
                var y = offsetY + ((bounds.MaxLat - point.Lat) * scale);
                builder.Append(" L");
                builder.Append(x.ToString("0.###", CultureInfo.InvariantCulture));
                builder.Append(" ");
                builder.Append(y.ToString("0.###", CultureInfo.InvariantCulture));
            }

            builder.Append(" Z ");
        }

        return builder.ToString().Trim();
    }

    private static string ColorByScore(double score)
    {
        var clamped = Math.Clamp(score, 0d, 1d);
        if (clamped <= 0.5d)
        {
            return Lerp("#d73027", "#fee08b", clamped / 0.5d);
        }

        return Lerp("#fee08b", "#1a9850", (clamped - 0.5d) / 0.5d);
    }

    private static string Lerp(string fromHex, string toHex, double t)
    {
        var from = ParseHex(fromHex);
        var to = ParseHex(toHex);
        var r = (int)Math.Round(from.R + ((to.R - from.R) * t));
        var g = (int)Math.Round(from.G + ((to.G - from.G) * t));
        var b = (int)Math.Round(from.B + ((to.B - from.B) * t));
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static (int R, int G, int B) ParseHex(string hex)
    {
        var clean = hex.TrimStart('#');
        var r = int.Parse(clean.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = int.Parse(clean.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = int.Parse(clean.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (r, g, b);
    }

    private static (List<BrazilStateShape> States, (double MinLon, double MaxLon, double MinLat, double MaxLat) Bounds) LoadStates(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var features = document.RootElement.GetProperty("features");

        var states = new List<BrazilStateShape>();
        var minLon = double.MaxValue;
        var maxLon = double.MinValue;
        var minLat = double.MaxValue;
        var maxLat = double.MinValue;

        foreach (var feature in features.EnumerateArray())
        {
            var properties = feature.GetProperty("properties");
            var uf = properties.GetProperty("sigla").GetString() ?? string.Empty;
            var name = properties.GetProperty("name").GetString() ?? uf;
            if (string.IsNullOrWhiteSpace(uf))
            {
                continue;
            }

            var geometry = feature.GetProperty("geometry");
            var type = geometry.GetProperty("type").GetString();
            var coordinates = geometry.GetProperty("coordinates");
            var rings = new List<IReadOnlyList<(double Lon, double Lat)>>();

            if (string.Equals(type, "Polygon", StringComparison.OrdinalIgnoreCase))
            {
                ParsePolygon(coordinates, rings, ref minLon, ref maxLon, ref minLat, ref maxLat);
            }
            else if (string.Equals(type, "MultiPolygon", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var polygon in coordinates.EnumerateArray())
                {
                    ParsePolygon(polygon, rings, ref minLon, ref maxLon, ref minLat, ref maxLat);
                }
            }

            states.Add(new BrazilStateShape(uf.Trim().ToUpperInvariant(), name, rings));
        }

        return (states, (minLon, maxLon, minLat, maxLat));
    }

    private static void ParsePolygon(
        JsonElement polygonElement,
        ICollection<IReadOnlyList<(double Lon, double Lat)>> rings,
        ref double minLon,
        ref double maxLon,
        ref double minLat,
        ref double maxLat)
    {
        foreach (var ringElement in polygonElement.EnumerateArray())
        {
            var ring = new List<(double Lon, double Lat)>();
            foreach (var point in ringElement.EnumerateArray())
            {
                if (point.GetArrayLength() < 2)
                {
                    continue;
                }

                var lon = point[0].GetDouble();
                var lat = point[1].GetDouble();
                ring.Add((lon, lat));
                minLon = Math.Min(minLon, lon);
                maxLon = Math.Max(maxLon, lon);
                minLat = Math.Min(minLat, lat);
                maxLat = Math.Max(maxLat, lat);
            }

            if (ring.Count >= 3)
            {
                rings.Add(ring);
            }
        }
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;
}

public sealed record BrazilStateShape(
    string Uf,
    string Name,
    IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>> Rings);
