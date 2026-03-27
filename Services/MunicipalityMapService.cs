using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using CompetPorto.Web.Models;

namespace CompetPorto.Web.Services;

public sealed class MunicipalityMapService
{
    private const int DefaultWidth = 980;
    private const int DefaultHeight = 920;
    private const double TieEpsilonKm = 0.25;

    private static readonly RoutePortConfig[] RoutePorts =
    [
        new(RouteNames.Imetame, [new PortPoint("ES", "Aracruz")]),
        new(RouteNames.Santos, [new PortPoint("SP", "Santos"), new PortPoint("BA", "Salvador")]),
        new(RouteNames.Rio, [new PortPoint("RJ", "Rio de Janeiro")])
    ];

    private readonly List<MunicipalityShape> _municipalities;
    private readonly Dictionary<string, MunicipalityShape> _municipalityByKey;
    private readonly (double MinLon, double MaxLon, double MinLat, double MaxLat) _bounds;

    public MunicipalityMapService(string municipalitiesDirectory)
    {
        if (!Directory.Exists(municipalitiesDirectory))
        {
            throw new DirectoryNotFoundException($"Pasta de geometrias municipais nao encontrada: {municipalitiesDirectory}");
        }

        (_municipalities, _municipalityByKey, _bounds) = LoadMunicipalities(municipalitiesDirectory);
        BuildDefaultPaths();
    }

    public MunicipalityMapRenderResult BuildColoredMapSvg(
        SimulationResult simulation,
        double corridorKm = 55,
        int width = DefaultWidth,
        int height = DefaultHeight)
    {
        var includedStates = simulation.Cities
            .Select(city => city.State)
            .Where(state => !string.IsNullOrWhiteSpace(state))
            .Select(state => state.Trim().ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var routeConfig in RoutePorts)
        {
            foreach (var port in routeConfig.Ports)
            {
                includedStates.Add(port.Uf);
            }
        }

        var cityInfoByKey = simulation.Cities
            .GroupBy(city => BuildKey(city.State, city.City), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var routeSegments = BuildRouteSegments(simulation);
        var propagatedRouteByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var municipality in _municipalities.Where(item => includedStates.Contains(item.Uf)))
        {
            var key = BuildKey(municipality.Uf, municipality.Name);
            if (cityInfoByKey.ContainsKey(key))
            {
                continue;
            }

            var winnerRoute = ResolveRouteByClosestCorridor(municipality.Centroid, routeSegments, corridorKm);
            if (!string.IsNullOrWhiteSpace(winnerRoute))
            {
                propagatedRouteByKey[key] = winnerRoute;
            }
        }

        var propagatedImetame = propagatedRouteByKey.Count(item => item.Value == RouteNames.Imetame);
        var propagatedSantos = propagatedRouteByKey.Count(item => item.Value == RouteNames.Santos);
        var propagatedRio = propagatedRouteByKey.Count(item => item.Value == RouteNames.Rio);

        var scale = BuildScale(width, height, out var offsetX, out var offsetY);
        var builder = new StringBuilder();
        builder.Append($"<svg viewBox=\"0 0 {width} {height}\" role=\"img\" aria-label=\"Mapa municipal de competitividade\">");
        builder.Append("<rect x=\"0\" y=\"0\" width=\"100%\" height=\"100%\" fill=\"#f5f7f3\"/>");
        builder.Append("<g id=\"map-content\">");

        foreach (var municipality in _municipalities.Where(item => includedStates.Contains(item.Uf)))
        {
            var key = BuildKey(municipality.Uf, municipality.Name);
            var hasDirectData = cityInfoByKey.TryGetValue(key, out var cityInfo);
            var winner = hasDirectData
                ? cityInfo!.WinnerAll
                : propagatedRouteByKey.TryGetValue(key, out var propagatedRoute)
                    ? propagatedRoute
                    : string.Empty;

            var fill = winner switch
            {
                RouteNames.Imetame => "#2A9D62",
                RouteNames.Santos => "#E9A12A",
                RouteNames.Rio => "#D55345",
                _ => "#D2D7CF"
            };

            var origin = hasDirectData ? "direto" : string.IsNullOrWhiteSpace(winner) ? "sem carga" : $"expandido (caminho {winner})";
            var diff = hasDirectData ? cityInfo!.DifferenceToBestOther : null;
            var export = hasDirectData ? cityInfo!.ExportContainers : 0d;
            var import = hasDirectData ? cityInfo!.ImportContainers : 0d;
            var containers = hasDirectData ? cityInfo!.TotalContainers : 0d;

            var diffText = diff is null ? "sem diferenca calculada" : diff.Value.ToString("C2", CultureInfo.GetCultureInfo("pt-BR"));
            var winnerText = string.IsNullOrWhiteSpace(winner) ? "Sem vencedor" : winner;
            var title = $"{municipality.Uf} - {municipality.Name} | Vencedor: {winnerText} | Diferenca Imetame: {diffText} | Containers: {containers:N0} | Origem: {origin}";

            var path = (width == DefaultWidth && height == DefaultHeight && !string.IsNullOrWhiteSpace(municipality.DefaultPath))
                ? municipality.DefaultPath
                : BuildPath(municipality.Rings, scale, offsetX, offsetY);

            builder.Append($"<path class=\"map-feature map-municipio\" data-kind=\"municipio\" data-uf=\"{Escape(municipality.Uf)}\" data-name=\"{Escape(municipality.Name)}\" data-winner=\"{Escape(winnerText)}\" data-origin=\"{Escape(origin)}\" data-diff=\"{Escape(ToInvariant(diff))}\" data-containers=\"{Escape(ToInvariant(containers))}\" data-export=\"{Escape(ToInvariant(export))}\" data-import=\"{Escape(ToInvariant(import))}\" d=\"{path}\" fill=\"{fill}\" stroke=\"#FFFFFF\" stroke-width=\"0.2\" fill-rule=\"evenodd\">");
            builder.Append($"<title>{SecurityElement.Escape(title)}</title>");
            builder.Append("</path>");
        }

        builder.Append("</g>");
        builder.Append("</svg>");

        return new MunicipalityMapRenderResult(
            builder.ToString(),
            cityInfoByKey.Count,
            propagatedRouteByKey.Count,
            propagatedImetame,
            propagatedSantos,
            propagatedRio);
    }

    private Dictionary<string, List<RouteSegment>> BuildRouteSegments(SimulationResult simulation)
    {
        var result = new Dictionary<string, List<RouteSegment>>(StringComparer.OrdinalIgnoreCase);

        var routePortCentroids = new Dictionary<string, List<(double Lon, double Lat)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var routeConfig in RoutePorts)
        {
            var centroids = routeConfig.Ports
                .Select(port => TryGetCentroid(port.Uf, port.Municipality))
                .Where(point => point is not null)
                .Select(point => point!.Value)
                .ToList();
            routePortCentroids[routeConfig.Route] = centroids;
        }

        var winnersByRoute = simulation.Cities
            .GroupBy(city => city.WinnerAll, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var route in new[] { RouteNames.Imetame, RouteNames.Santos, RouteNames.Rio })
        {
            var segments = new List<RouteSegment>();
            if (!winnersByRoute.TryGetValue(route, out var winners) || winners.Count == 0)
            {
                result[route] = segments;
                continue;
            }

            if (!routePortCentroids.TryGetValue(route, out var ports) || ports.Count == 0)
            {
                result[route] = segments;
                continue;
            }

            foreach (var winner in winners)
            {
                var key = BuildKey(winner.State, winner.City);
                if (!_municipalityByKey.TryGetValue(key, out var winnerShape))
                {
                    continue;
                }

                var start = winnerShape.Centroid;
                var end = ports
                    .OrderBy(port => GreatCircleDistanceKm(start, port))
                    .First();
                segments.Add(new RouteSegment(start, end));
            }

            result[route] = segments;
        }

        return result;
    }

    private string ResolveRouteByClosestCorridor(
        (double Lon, double Lat) point,
        IReadOnlyDictionary<string, List<RouteSegment>> routeSegments,
        double corridorKm)
    {
        string winnerRoute = string.Empty;
        var bestDistance = double.MaxValue;

        foreach (var route in new[] { RouteNames.Imetame, RouteNames.Santos, RouteNames.Rio })
        {
            if (!routeSegments.TryGetValue(route, out var segments) || segments.Count == 0)
            {
                continue;
            }

            var routeDistance = ClosestDistanceToSegments(point, segments, corridorKm);
            if (routeDistance is null)
            {
                continue;
            }

            if (routeDistance.Value + TieEpsilonKm < bestDistance)
            {
                bestDistance = routeDistance.Value;
                winnerRoute = route;
                continue;
            }

            if (Math.Abs(routeDistance.Value - bestDistance) <= TieEpsilonKm &&
                string.Compare(route, winnerRoute, StringComparison.OrdinalIgnoreCase) < 0)
            {
                winnerRoute = route;
            }
        }

        return winnerRoute;
    }

    private static double? ClosestDistanceToSegments(
        (double Lon, double Lat) point,
        IReadOnlyList<RouteSegment> segments,
        double corridorKm)
    {
        double? bestDistance = null;
        foreach (var segment in segments)
        {
            var distance = DistancePointToSegmentKm(point, segment.Start, segment.End, out var projectedRatio);
            if (projectedRatio < 0 || projectedRatio > 1 || distance > corridorKm)
            {
                continue;
            }

            if (bestDistance is null || distance < bestDistance.Value)
            {
                bestDistance = distance;
            }
        }

        return bestDistance;
    }

    private (double Lon, double Lat)? TryGetCentroid(string uf, string municipality)
    {
        var key = BuildKey(uf, municipality);
        return _municipalityByKey.TryGetValue(key, out var shape) ? shape.Centroid : null;
    }

    private void BuildDefaultPaths()
    {
        var scale = BuildScale(DefaultWidth, DefaultHeight, out var offsetX, out var offsetY);
        for (var index = 0; index < _municipalities.Count; index++)
        {
            var municipality = _municipalities[index];
            var defaultPath = BuildPath(municipality.Rings, scale, offsetX, offsetY);
            _municipalities[index] = municipality with { DefaultPath = defaultPath };
            _municipalityByKey[BuildKey(municipality.Uf, municipality.Name)] = _municipalities[index];
        }
    }

    private static double DistancePointToSegmentKm(
        (double Lon, double Lat) point,
        (double Lon, double Lat) segmentStart,
        (double Lon, double Lat) segmentEnd,
        out double projectionRatio)
    {
        var referenceLat = (segmentStart.Lat + segmentEnd.Lat + point.Lat) / 3d;
        var a = ToKilometerCoordinate(segmentStart, referenceLat);
        var b = ToKilometerCoordinate(segmentEnd, referenceLat);
        var p = ToKilometerCoordinate(point, referenceLat);

        var abX = b.X - a.X;
        var abY = b.Y - a.Y;
        var apX = p.X - a.X;
        var apY = p.Y - a.Y;
        var denominator = (abX * abX) + (abY * abY);
        if (denominator <= 0.000001)
        {
            projectionRatio = 0;
            return Math.Sqrt((apX * apX) + (apY * apY));
        }

        projectionRatio = ((apX * abX) + (apY * abY)) / denominator;
        var t = Math.Clamp(projectionRatio, 0, 1);
        var closestX = a.X + (abX * t);
        var closestY = a.Y + (abY * t);
        var dx = p.X - closestX;
        var dy = p.Y - closestY;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static (double X, double Y) ToKilometerCoordinate((double Lon, double Lat) coordinate, double referenceLat)
    {
        var latRad = referenceLat * Math.PI / 180d;
        var kmPerLon = 111.320d * Math.Cos(latRad);
        var kmPerLat = 110.574d;
        return (coordinate.Lon * kmPerLon, coordinate.Lat * kmPerLat);
    }

    private static double GreatCircleDistanceKm((double Lon, double Lat) a, (double Lon, double Lat) b)
    {
        var radius = 6371.0;
        var lat1 = a.Lat * Math.PI / 180d;
        var lat2 = b.Lat * Math.PI / 180d;
        var dLat = (b.Lat - a.Lat) * Math.PI / 180d;
        var dLon = (b.Lon - a.Lon) * Math.PI / 180d;
        var hav = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                  Math.Cos(lat1) * Math.Cos(lat2) *
                  Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(hav), Math.Sqrt(1 - hav));
        return radius * c;
    }

    private double BuildScale(int width, int height, out double offsetX, out double offsetY)
    {
        const int padding = 20;
        var scaleX = (width - (2d * padding)) / (_bounds.MaxLon - _bounds.MinLon);
        var scaleY = (height - (2d * padding)) / (_bounds.MaxLat - _bounds.MinLat);
        var scale = Math.Min(scaleX, scaleY);
        var drawWidth = (_bounds.MaxLon - _bounds.MinLon) * scale;
        var drawHeight = (_bounds.MaxLat - _bounds.MinLat) * scale;
        offsetX = padding + ((width - (2d * padding) - drawWidth) / 2d);
        offsetY = padding + ((height - (2d * padding) - drawHeight) / 2d);
        return scale;
    }

    private string BuildPath(IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>> rings, double scale, double offsetX, double offsetY)
    {
        var builder = new StringBuilder();
        foreach (var ring in rings)
        {
            if (ring.Count < 3)
            {
                continue;
            }

            var first = ring[0];
            var firstX = offsetX + ((first.Lon - _bounds.MinLon) * scale);
            var firstY = offsetY + ((_bounds.MaxLat - first.Lat) * scale);
            builder.Append("M");
            builder.Append(firstX.ToString("0.###", CultureInfo.InvariantCulture));
            builder.Append(" ");
            builder.Append(firstY.ToString("0.###", CultureInfo.InvariantCulture));

            for (var index = 1; index < ring.Count; index++)
            {
                var point = ring[index];
                var x = offsetX + ((point.Lon - _bounds.MinLon) * scale);
                var y = offsetY + ((_bounds.MaxLat - point.Lat) * scale);
                builder.Append(" L");
                builder.Append(x.ToString("0.###", CultureInfo.InvariantCulture));
                builder.Append(" ");
                builder.Append(y.ToString("0.###", CultureInfo.InvariantCulture));
            }

            builder.Append(" Z ");
        }

        return builder.ToString().Trim();
    }

    private static string BuildKey(string state, string municipality) =>
        $"{state.Trim().ToUpperInvariant()}|{Normalize(municipality)}";

    private static string Normalize(string text)
    {
        var normalized = text.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character) || char.IsWhiteSpace(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static (
        List<MunicipalityShape> Shapes,
        Dictionary<string, MunicipalityShape> ShapeByKey,
        (double MinLon, double MaxLon, double MinLat, double MaxLat) Bounds) LoadMunicipalities(string directory)
    {
        var shapes = new List<MunicipalityShape>();
        var shapeByKey = new Dictionary<string, MunicipalityShape>(StringComparer.OrdinalIgnoreCase);
        var minLon = double.MaxValue;
        var maxLon = double.MinValue;
        var minLat = double.MaxValue;
        var maxLat = double.MinValue;

        foreach (var file in Directory.EnumerateFiles(directory, "*.min.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var features = document.RootElement.GetProperty("features");
            foreach (var feature in features.EnumerateArray())
            {
                var properties = feature.GetProperty("properties");
                var uf = properties.GetProperty("UF").GetString() ?? string.Empty;
                var municipality = properties.GetProperty("NOME").GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(uf) || string.IsNullOrWhiteSpace(municipality))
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

                if (rings.Count == 0)
                {
                    continue;
                }

                var centroid = CalculateCentroid(rings);
                var shape = new MunicipalityShape(uf.Trim().ToUpperInvariant(), municipality.Trim(), rings, centroid, string.Empty);
                shapes.Add(shape);
                shapeByKey[BuildKey(shape.Uf, shape.Name)] = shape;
            }
        }

        return (shapes, shapeByKey, (minLon, maxLon, minLat, maxLat));
    }

    private static (double Lon, double Lat) CalculateCentroid(IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>> rings)
    {
        var totalLon = 0d;
        var totalLat = 0d;
        var count = 0;
        foreach (var ring in rings)
        {
            foreach (var point in ring)
            {
                totalLon += point.Lon;
                totalLat += point.Lat;
                count++;
            }
        }

        if (count == 0)
        {
            return (0, 0);
        }

        return (totalLon / count, totalLat / count);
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

    private static string ToInvariant(double? value) =>
        value?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;
}

public sealed record MunicipalityMapRenderResult(
    string Svg,
    int DirectMunicipalities,
    int PropagatedMunicipalities,
    int PropagatedImetame,
    int PropagatedSantos,
    int PropagatedRio);

public sealed record MunicipalityShape(
    string Uf,
    string Name,
    IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>> Rings,
    (double Lon, double Lat) Centroid,
    string DefaultPath);

public sealed record PortPoint(string Uf, string Municipality);
public sealed record RoutePortConfig(string Route, IReadOnlyList<PortPoint> Ports);
public sealed record RouteSegment((double Lon, double Lat) Start, (double Lon, double Lat) End);
