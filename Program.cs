using CompetPorto.Web.Models;
using CompetPorto.Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<CompetitivenessSimulationService>();
builder.Services.AddSingleton(sp =>
{
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    var geoJsonPath = Path.Combine(env.ContentRootPath, "Data", "brazil-states.geojson");
    return new BrazilMapService(geoJsonPath);
});
builder.Services.AddSingleton(sp =>
{
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    var municipalitiesDirectory = Path.Combine(env.ContentRootPath, "Data", "municipios");
    return new MunicipalityMapService(municipalitiesDirectory);
});

var app = builder.Build();

app.MapGet("/", (
    HttpRequest request,
    IWebHostEnvironment environment,
    CompetitivenessSimulationService simulator,
    BrazilMapService mapService,
    MunicipalityMapService municipalityMapService) =>
{
    var defaultWorkbookPath = Path.Combine(environment.ContentRootPath, "Data", "Simulador.xlsx");
    var workbookValue = request.Query.TryGetValue("arquivo", out var workbookValues)
        ? workbookValues.FirstOrDefault()
        : null;
    var workbookPath = !string.IsNullOrWhiteSpace(workbookValue)
        ? workbookValue.Trim()
        : defaultWorkbookPath;

    DiscountMode? modeOverride = request.Query.TryGetValue("modo", out var modeValues)
        ? DiscountModeExtensions.Parse(modeValues.FirstOrDefault(), DiscountMode.Percentage)
        : null;

    var discountOverride = request.Query.TryGetValue("valor", out var discountValues)
        ? TryParseNumber(discountValues.FirstOrDefault())
        : null;

    var mapView = MapViewModeExtensions.Parse(request.Query.TryGetValue("visao", out var viewValues)
        ? viewValues.FirstOrDefault()
        : null);
    var activeTab = DashboardTabExtensions.Parse(request.Query.TryGetValue("aba", out var tabValues)
        ? tabValues.FirstOrDefault()
        : null);
    var savedMessage = request.Query.TryGetValue("salvo", out var saveValues) &&
                       string.Equals(saveValues.FirstOrDefault(), "1", StringComparison.OrdinalIgnoreCase)
        ? "Configuracoes salvas. Tabela de calculos atualizada no SQLite."
        : null;
    var uiErrorMessage = request.Query.TryGetValue("erro", out var errorValues)
        ? errorValues.FirstOrDefault()
        : null;

    try
    {
        var simulation = simulator.Run(new SimulationRequest(workbookPath, modeOverride, discountOverride));
        var configuration = simulator.GetConfiguration(workbookPath);
        var cityBaseRecords = simulator.GetCityBaseRecords();
        var municipalityMap = municipalityMapService.BuildColoredMapSvg(simulation);

        string mapSvg;
        string mapSubtitle;
        if (mapView == MapViewMode.Municipality)
        {
            mapSvg = municipalityMap.Svg;
            mapSubtitle =
                $"Cobertura direta: {municipalityMap.DirectMunicipalities:N0} municipios com carga. " +
                $"Expansao por corredor (sem carga): {municipalityMap.PropagatedMunicipalities:N0} " +
                $"[Imetame: {municipalityMap.PropagatedImetame:N0}, Santos: {municipalityMap.PropagatedSantos:N0}, Rio: {municipalityMap.PropagatedRio:N0}].";
        }
        else
        {
            var summaryByState = simulation.States.ToDictionary(x => x.State, StringComparer.OrdinalIgnoreCase);
            mapSvg = mapService.BuildColoredMapSvg(summaryByState);
            mapSubtitle = "Cores baseadas no indice de vantagem da Imetame por UF.";
        }

        var html = DashboardHtmlRenderer.Render(
            simulation,
            configuration,
            cityBaseRecords,
            activeTab,
            simulation.AppliedMode,
            simulation.AppliedDiscount,
            mapView,
            mapSvg,
            mapSubtitle,
            municipalityMap.Svg,
            infoMessage: savedMessage,
            errorMessage: uiErrorMessage);

        return Results.Content(html, "text/html; charset=utf-8");
    }
    catch (Exception exception)
    {
        SimulationConfiguration? configuration = null;
        IReadOnlyList<CityBaseRecord> cityBaseRecords = [];
        try
        {
            configuration = simulator.GetConfiguration(workbookPath);
            cityBaseRecords = simulator.GetCityBaseRecords();
        }
        catch
        {
            // If bootstrap fails we still render an error page with empty config tables.
        }

        var mode = modeOverride ?? DiscountMode.Percentage;
        var discount = discountOverride ?? 0;
        var html = DashboardHtmlRenderer.Render(
            result: null,
            configuration: configuration,
            cityBaseRecords: cityBaseRecords,
            activeTab: activeTab,
            mode: mode,
            discountValue: discount,
            mapView: mapView,
            mapSvg: string.Empty,
            mapSubtitle: string.Empty,
            printMunicipalityMapSvg: string.Empty,
            infoMessage: savedMessage,
            errorMessage: uiErrorMessage ?? exception.Message);
        return Results.Content(html, "text/html; charset=utf-8");
    }
});

app.MapPost("/configuracoes", async (HttpRequest request, CompetitivenessSimulationService simulator) =>
{
    var form = await request.ReadFormAsync();
    var mapView = MapViewModeExtensions.Parse(form["visao"].FirstOrDefault());

    try
    {
        var update = BuildConfigurationUpdate(form);
        simulator.UpdateConfiguration(update);
        return Results.Redirect($"/?aba=config&visao={mapView.ToQueryValue()}&salvo=1");
    }
    catch (Exception exception)
    {
        return Results.Redirect($"/?aba=config&visao={mapView.ToQueryValue()}&erro={Uri.EscapeDataString(exception.Message)}");
    }
});

app.MapGet("/api/simulacao", (
    HttpRequest request,
    IWebHostEnvironment environment,
    CompetitivenessSimulationService simulator) =>
{
    var defaultWorkbookPath = Path.Combine(environment.ContentRootPath, "Data", "Simulador.xlsx");
    var workbookValue = request.Query.TryGetValue("arquivo", out var workbookValues)
        ? workbookValues.FirstOrDefault()
        : null;
    var workbookPath = !string.IsNullOrWhiteSpace(workbookValue)
        ? workbookValue.Trim()
        : defaultWorkbookPath;

    DiscountMode? modeOverride = request.Query.TryGetValue("modo", out var modeValues)
        ? DiscountModeExtensions.Parse(modeValues.FirstOrDefault(), DiscountMode.Percentage)
        : null;

    var discountOverride = request.Query.TryGetValue("valor", out var discountValues)
        ? TryParseNumber(discountValues.FirstOrDefault())
        : null;

    var simulation = simulator.Run(new SimulationRequest(workbookPath, modeOverride, discountOverride));
    return Results.Json(simulation);
});

app.Run();

static SimulationConfigurationUpdate BuildConfigurationUpdate(IFormCollection form)
{
    var defaultMode = DiscountModeExtensions.Parse(form["defaultMode"].FirstOrDefault(), DiscountMode.Percentage);
    var appliedMode = DiscountModeExtensions.Parse(form["appliedMode"].FirstOrDefault(), defaultMode);

    return new SimulationConfigurationUpdate(
        DieselSantos: ParseRequiredNumber(form, "dieselSantos"),
        DieselRio: ParseRequiredNumber(form, "dieselRio"),
        DieselImetame: ParseRequiredNumber(form, "dieselImetame"),
        Depreciation: ParseRequiredNumber(form, "depreciation"),
        TruckEfficiency: ParseRequiredNumber(form, "truckEfficiency"),
        DifferentialFactor: ParseRequiredNumber(form, "differentialFactor"),
        FlatDiscount: ParseRequiredNumber(form, "flatDiscount"),
        DefaultMode: defaultMode,
        TireCost: ParseRequiredNumber(form, "tireCost"),
        MaintenanceCost: ParseRequiredNumber(form, "maintenanceCost"),
        DriverHourlyCost: ParseRequiredNumber(form, "driverHourlyCost"),
        AverageSpeed: ParseRequiredNumber(form, "averageSpeed"),
        AxleCount: ParseRequiredNumber(form, "axleCount"),
        AppliedMode: appliedMode,
        AppliedDiscount: ParseRequiredNumber(form, "appliedDiscount"));
}

static double ParseRequiredNumber(IFormCollection form, string key)
{
    var raw = form[key].FirstOrDefault();
    var parsed = TryParseNumber(raw);
    if (parsed is null)
    {
        throw new InvalidOperationException($"Valor invalido para o campo '{key}'.");
    }

    return parsed.Value;
}

static double? TryParseNumber(string? raw)
{
    return NumberParser.TryParse(raw);
}
