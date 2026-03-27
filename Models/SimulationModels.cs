using System.Globalization;

namespace CompetPorto.Web.Models;

public enum DiscountMode
{
    Percentage,
    Flat
}

public enum MapViewMode
{
    State,
    Municipality
}

public enum DashboardTab
{
    Dashboard,
    Settings
}

public static class MapViewModeExtensions
{
    public static MapViewMode Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return MapViewMode.State;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized is "municipio" or "municipios" or "city" or "cities"
            ? MapViewMode.Municipality
            : MapViewMode.State;
    }

    public static string ToQueryValue(this MapViewMode mode) =>
        mode == MapViewMode.Municipality ? "municipio" : "uf";

    public static string ToDisplayName(this MapViewMode mode) =>
        mode == MapViewMode.Municipality ? "Municipios" : "Estados";
}

public static class DashboardTabExtensions
{
    public static DashboardTab Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DashboardTab.Dashboard;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized is "config" or "configuracoes" or "settings"
            ? DashboardTab.Settings
            : DashboardTab.Dashboard;
    }

    public static string ToQueryValue(this DashboardTab tab) =>
        tab == DashboardTab.Settings ? "config" : "painel";
}

public static class DiscountModeExtensions
{
    public static DiscountMode Parse(string? raw, DiscountMode fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        if (normalized is "f" or "flat")
        {
            return DiscountMode.Flat;
        }

        if (normalized is "p" or "percentual" or "percentage")
        {
            return DiscountMode.Percentage;
        }

        return fallback;
    }

    public static string ToQueryValue(this DiscountMode mode) =>
        mode == DiscountMode.Flat ? "f" : "p";

    public static string ToDisplayName(this DiscountMode mode) =>
        mode == DiscountMode.Flat ? "FLAT (R$)" : "Diferencial (%)";
}

public sealed record SimulationRequest(
    string WorkbookPath,
    DiscountMode? ModeOverride,
    double? DiscountOverride);

public sealed record WorkbookParameters(
    double DieselSantos,
    double DieselRio,
    double DieselImetame,
    double Depreciation,
    double TruckEfficiency,
    double DifferentialFactor,
    double FlatDiscount,
    DiscountMode DefaultMode,
    double TireCost,
    double MaintenanceCost,
    double DriverHourlyCost,
    double AverageSpeed,
    double AxleCount);

public sealed record CityResult(
    string State,
    string Zone,
    string City,
    double? RioDistance,
    double? SantosDistance,
    double? ImetameDistance,
    double? RioTotal,
    double? SantosTotal,
    double? ImetameTotal,
    string WinnerAll,
    string WinnerSantosVsImetame,
    double DefaultStateRadius,
    double RadiusAll,
    double RadiusSantosVsImetame,
    double? DifferenceToBestOther,
    double ExportContainers,
    double ImportContainers)
{
    public double TotalContainers => ExportContainers + ImportContainers;
}

public sealed record CityBaseRecord(
    int Id,
    string State,
    string Zone,
    string City,
    double? RioDistance,
    double? SantosDistance,
    double? ImetameDistance,
    double ExportContainers,
    double ImportContainers,
    double DefaultStateRadius)
{
    public double TotalContainers => ExportContainers + ImportContainers;
}

public sealed record StateSummary(
    string State,
    int TotalCities,
    int ImetameWinningCities,
    int SantosWinningCities,
    int RioWinningCities,
    double TotalContainers,
    double ImetameWinningContainers,
    double AdvantageIndex,
    string DominantRoute);

public sealed record SimulationResult(
    string WorkbookPath,
    WorkbookParameters Parameters,
    DiscountMode AppliedMode,
    double AppliedDiscount,
    IReadOnlyList<CityResult> Cities,
    IReadOnlyList<StateSummary> States)
{
    public int TotalCities => Cities.Count;
    public int ImetameWinningCities => Cities.Count(x => x.WinnerAll == RouteNames.Imetame);
    public double ImetameCityShare => TotalCities == 0 ? 0 : ImetameWinningCities / (double)TotalCities;
    public double TotalContainers => Cities.Sum(x => x.TotalContainers);
    public double ImetameWinningContainers => Cities.Where(x => x.WinnerAll == RouteNames.Imetame).Sum(x => x.TotalContainers);
    public double ImetameContainerShare => TotalContainers <= 0 ? 0 : ImetameWinningContainers / TotalContainers;
}

public sealed record SimulationConfiguration(
    WorkbookParameters Parameters,
    DiscountMode AppliedMode,
    double AppliedDiscount,
    string DatabasePath,
    DateTimeOffset? LastCalculatedAt,
    int BaseCityCount);

public sealed record SimulationConfigurationUpdate(
    double DieselSantos,
    double DieselRio,
    double DieselImetame,
    double Depreciation,
    double TruckEfficiency,
    double DifferentialFactor,
    double FlatDiscount,
    DiscountMode DefaultMode,
    double TireCost,
    double MaintenanceCost,
    double DriverHourlyCost,
    double AverageSpeed,
    double AxleCount,
    DiscountMode AppliedMode,
    double AppliedDiscount);

public static class RouteNames
{
    public const string Rio = "RIO";
    public const string Santos = "SANTOS";
    public const string Imetame = "IMETAME";
}

public static class NumberParser
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static double? TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var compact = trimmed.Replace(" ", string.Empty);

        if (TryParseFlexible(compact, out var flexible))
        {
            return flexible;
        }

        if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, Invariant, out var valueInvariant))
        {
            return valueInvariant;
        }

        if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, PtBr, out var valuePtBr))
        {
            return valuePtBr;
        }

        return null;
    }

    private static bool TryParseFlexible(string compact, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(compact))
        {
            return false;
        }

        if (compact.Contains(',') && !compact.Contains('.'))
        {
            var normalized = compact.Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, Invariant, out value);
        }

        if (compact.Contains('.') && compact.Contains(','))
        {
            var lastDot = compact.LastIndexOf('.');
            var lastComma = compact.LastIndexOf(',');
            if (lastComma > lastDot)
            {
                var normalized = compact.Replace(".", string.Empty).Replace(',', '.');
                return double.TryParse(normalized, NumberStyles.Float, Invariant, out value);
            }

            var invariantLike = compact.Replace(",", string.Empty);
            return double.TryParse(invariantLike, NumberStyles.Float, Invariant, out value);
        }

        return double.TryParse(compact, NumberStyles.Float, Invariant, out value);
    }
}
