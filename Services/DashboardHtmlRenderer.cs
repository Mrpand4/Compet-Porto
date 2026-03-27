using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CompetPorto.Web.Models;

namespace CompetPorto.Web.Services;

public static class DashboardHtmlRenderer
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Render(
        SimulationResult? result,
        SimulationConfiguration? configuration,
        IReadOnlyList<CityBaseRecord> cityBaseRecords,
        DashboardTab activeTab,
        DiscountMode mode,
        double discountValue,
        MapViewMode mapView,
        string mapSvg,
        string mapSubtitle,
        string printMunicipalityMapSvg,
        string? infoMessage = null,
        string? errorMessage = null)
    {
        var effectiveMode = result?.AppliedMode ?? mode;
        var effectiveDiscount = result?.AppliedDiscount ?? discountValue;
        var parameters = configuration?.Parameters ?? new WorkbookParameters(
            0, 0, 0, 0, 1, 1, 0, DiscountMode.Percentage, 0, 0, 0, 1, 0);

        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html lang=\"pt-BR\">");
        html.AppendLine("<head>");
        html.AppendLine("<meta charset=\"utf-8\"/>");
        html.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>");
        html.AppendLine("<title>Simulador de Competitividade - Porto Imetame</title>");
        html.AppendLine("<style>");
        html.AppendLine("""
*{box-sizing:border-box}body{margin:0;font-family:'Segoe UI',Tahoma,sans-serif;background:#f2f3ef;color:#212121}
main{max-width:1540px;margin:0 auto;padding:20px}
h1{margin:0 0 12px;font-size:28px}h2{margin:0 0 8px;font-size:20px}
.card{background:#fff;border:1px solid #d8ddd5;border-radius:14px;padding:16px;margin-bottom:16px;box-shadow:0 6px 18px rgba(0,0,0,.04)}
.tabs{display:flex;gap:10px;margin:0 0 12px}
.tab-link{display:inline-block;padding:10px 14px;border-radius:10px;text-decoration:none;color:#2b3a32;background:#e7ece4;border:1px solid #ccd6c7;font-weight:600}
.tab-link.active{background:#1c6d3f;color:#fff;border-color:#1c6d3f}
.tab-link:hover{filter:brightness(0.98)}
form{display:grid;grid-template-columns:1.3fr auto auto;gap:12px;align-items:end}
.settings-form{display:block}
.settings-grid{display:grid;grid-template-columns:repeat(4,minmax(160px,1fr));gap:10px}
label{display:block;font-size:12px;font-weight:600;color:#334}
input,select,button{width:100%;padding:10px;border-radius:10px;border:1px solid #bcc5b7;background:#fff;font-size:14px}
button{background:#1c6d3f;color:#fff;font-weight:700;cursor:pointer}button:hover{background:#155130}
.btn-secondary{background:#334b3e}.btn-secondary:hover{background:#27392f}
.metrics{display:grid;grid-template-columns:repeat(4,minmax(120px,1fr));gap:10px}
.metric{padding:12px;border:1px solid #d8ddd5;border-radius:10px;background:#fbfcfa}.metric b{display:block;font-size:20px;margin-top:5px}
.layout{display:grid;grid-template-columns:1.2fr .95fr;gap:16px}
.map{background:#eef3eb;border-radius:12px;border:1px solid #d8ddd5;padding:12px;position:relative}
.map-sub{font-size:12px;color:#445;line-height:1.45;margin:0 0 8px}
.map-canvas{overflow:auto;border-radius:10px;background:#f7faf5;border:1px solid #d6ddd1}
.map-canvas svg{display:block;width:100%;height:auto;cursor:grab;user-select:none}
.map-toolbar{position:absolute;top:18px;right:18px;display:flex;gap:6px;z-index:4}
.map-btn{width:34px;height:34px;padding:0;border-radius:8px;font-size:18px;line-height:1;background:#fff;color:#1e2a24;border:1px solid #b8c2b5}
.map-btn:hover{background:#f2f6ef}
.map-info{position:absolute;left:18px;bottom:18px;z-index:4;max-width:420px;padding:10px 12px;border-radius:10px;background:rgba(255,255,255,.93);border:1px solid #cfd8cb;backdrop-filter:blur(2px);font-size:12px;line-height:1.45}
.map-info b{display:block;font-size:13px;margin-bottom:4px}
.legend{display:flex;align-items:center;gap:8px;flex-wrap:wrap;font-size:12px;margin-top:8px}
.legend-bar{height:12px;width:220px;border-radius:30px;background:linear-gradient(90deg,#d73027,#fee08b,#1a9850);border:1px solid #9da68f}
.legend-pill{display:inline-flex;align-items:center;gap:6px;padding:4px 8px;border-radius:999px;background:#f7f9f5;border:1px solid #d8ddd5}
.dot{width:10px;height:10px;border-radius:50%}
path.map-feature{transition:filter .12s ease}path.map-feature:hover{filter:brightness(1.08)}
path.map-feature.selected{stroke:#111!important;stroke-width:1.4!important}
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{padding:8px;border-bottom:1px solid #ecefe8;text-align:left;white-space:nowrap}
th{position:sticky;top:0;background:#f8faf7;z-index:3}
th.sortable{cursor:pointer}th.sortable:hover{background:#eef4ea}
.table-box{max-height:560px;overflow:auto;border:1px solid #e1e6dc;border-radius:10px}
.filters th{top:36px;background:#f4f8f1;z-index:2}.filters input{padding:6px 8px;font-size:12px;border-radius:8px}
.danger{padding:12px;border-radius:10px;background:#ffe8e8;border:1px solid #f0b6b6;color:#7a1f1f;margin-bottom:12px}
.success{padding:12px;border-radius:10px;background:#e8f6ea;border:1px solid #b5d8bd;color:#1e5c30;margin-bottom:12px}
.muted{color:#536055}.count{font-size:12px;color:#415045;margin:6px 0 0}
.inline-note{font-size:12px;color:#445;line-height:1.45}
.print-only{display:none}
.print-report-header{display:flex;justify-content:space-between;align-items:flex-end;gap:12px;margin-bottom:10px}
.print-rule{font-size:13px;color:#2b3a32}
.print-metrics{display:grid;grid-template-columns:repeat(4,minmax(100px,1fr));gap:8px;margin:10px 0}
.print-metric{border:1px solid #d8ddd5;border-radius:8px;padding:8px;background:#fafcf8}
.print-map svg{max-height:520px}
@media (max-width:1180px){form{grid-template-columns:1fr}.settings-grid{grid-template-columns:repeat(2,minmax(140px,1fr))}.layout{grid-template-columns:1fr}.metrics{grid-template-columns:repeat(2,minmax(120px,1fr))}.map-info{position:static;margin-top:8px;max-width:none}}
@media print{
  @page{size:A4 portrait;margin:10mm}
  body{background:#fff;color:#111}
  .no-print{display:none!important}
  .print-only{display:block!important}
  .card{box-shadow:none;border:0;padding:0;margin:0}
  .print-report-header h1{font-size:20px;margin:0}
  .table-box{max-height:none;overflow:visible;border:0}
  th,td{font-size:11px;padding:5px}
  .print-map,.print-map *{-webkit-print-color-adjust:exact;print-color-adjust:exact}
}
""");
        html.AppendLine("</style>");
        html.AppendLine("</head>");
        html.AppendLine("<body>");
        html.AppendLine("<main>");
        html.AppendLine("<h1 class=\"no-print\">Simulador de Competitividade - Porto Imetame</h1>");

        html.AppendLine("<div class=\"tabs no-print\">");
        html.AppendLine($"<a class=\"tab-link {(activeTab == DashboardTab.Dashboard ? "active" : string.Empty)}\" href=\"/?aba=painel&visao={mapView.ToQueryValue()}\">Painel</a>");
        html.AppendLine($"<a class=\"tab-link {(activeTab == DashboardTab.Settings ? "active" : string.Empty)}\" href=\"/?aba=config&visao={mapView.ToQueryValue()}\">Configuracoes</a>");
        html.AppendLine("</div>");

        if (!string.IsNullOrWhiteSpace(infoMessage))
        {
            html.AppendLine($"<div class=\"success no-print\">{Encode(infoMessage)}</div>");
        }

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            html.AppendLine($"<div class=\"danger no-print\">{Encode(errorMessage)}</div>");
        }

        if (activeTab == DashboardTab.Dashboard)
        {
            html.AppendLine("<div class=\"card no-print\">");
            html.AppendLine("<form method=\"get\">");
            html.AppendLine("<input type=\"hidden\" name=\"aba\" value=\"painel\"/>");
            html.AppendLine("<div><label for=\"visao\">Visao do mapa</label>");
            html.AppendLine("<select id=\"visao\" name=\"visao\">");
            html.AppendLine($"<option value=\"uf\" {(mapView == MapViewMode.State ? "selected" : string.Empty)}>Estados</option>");
            html.AppendLine($"<option value=\"municipio\" {(mapView == MapViewMode.Municipality ? "selected" : string.Empty)}>Municipios</option>");
            html.AppendLine("</select></div>");
            html.AppendLine("<div><button type=\"submit\">Atualizar visual</button></div>");
            html.AppendLine("<div><button type=\"button\" id=\"print-report-btn\" class=\"btn-secondary\">Imprimir relatorio</button></div>");
            html.AppendLine("</form>");
            html.AppendLine("<p class=\"inline-note\" style=\"margin:10px 0 0\">Os calculos exibidos sao lidos do SQLite e recalculados ao salvar as configuracoes.</p>");
            html.AppendLine("</div>");
        }
        else
        {
            html.AppendLine("<div class=\"card no-print\">");
            html.AppendLine("<h2>Configuracoes e Parametros</h2>");
            html.AppendLine("<form class=\"settings-form\" method=\"post\" action=\"/configuracoes\">");
            html.AppendLine($"<input type=\"hidden\" name=\"visao\" value=\"{mapView.ToQueryValue()}\"/>");
            html.AppendLine("<div class=\"settings-grid\">");

            html.AppendLine(RenderNumberCentInput("dieselSantos", "Diesel Santos", parameters.DieselSantos));
            html.AppendLine(RenderNumberCentInput("dieselRio", "Diesel Rio", parameters.DieselRio));
            html.AppendLine(RenderNumberCentInput("dieselImetame", "Diesel Imetame", parameters.DieselImetame));
            html.AppendLine(RenderNumberCentInput("depreciation", "Depreciacao", parameters.Depreciation));
            html.AppendLine(RenderNumberCentInput("truckEfficiency", "Rendimento caminhao", parameters.TruckEfficiency));
            html.AppendLine(RenderNumberCentInput("differentialFactor", "Diferencial competitivo (%)", parameters.DifferentialFactor));
            html.AppendLine(RenderNumberInput("flatDiscount", "Desconto FLAT (R$)", parameters.FlatDiscount));
            html.AppendLine(RenderSelect(
                "defaultMode",
                "Regra padrao",
                new[]
                {
                    ("p", "Diferencial (%)", parameters.DefaultMode == DiscountMode.Percentage),
                    ("f", "FLAT (R$)", parameters.DefaultMode == DiscountMode.Flat)
                }));
            html.AppendLine(RenderNumberCentInput("tireCost", "Custo pneus", parameters.TireCost));
            html.AppendLine(RenderNumberCentInput("maintenanceCost", "Custo manutencao", parameters.MaintenanceCost));
            html.AppendLine(RenderNumberInput("driverHourlyCost", "Motorista / hora", parameters.DriverHourlyCost));
            html.AppendLine(RenderNumberInput("averageSpeed", "Velocidade media", parameters.AverageSpeed));
            html.AppendLine(RenderNumberInput("axleCount", "Qtd. eixos", parameters.AxleCount));
            html.AppendLine(RenderSelect(
                "appliedMode",
                "Regra em uso",
                new[]
                {
                    ("p", "Diferencial (%)", effectiveMode == DiscountMode.Percentage),
                    ("f", "FLAT (R$)", effectiveMode == DiscountMode.Flat)
                }));
            html.AppendLine(RenderNumberInput("appliedDiscount", "Valor da regra em uso", effectiveDiscount));

            html.AppendLine("</div>");
            html.AppendLine("<div style=\"margin-top:12px;display:flex;gap:10px;align-items:center\">");
            html.AppendLine("<button type=\"submit\" style=\"max-width:280px\">Salvar configuracoes e recalcular</button>");
            if (configuration is not null)
            {
                html.AppendLine($"<span class=\"muted\">Banco: {Encode(configuration.DatabasePath)} | Cidades base: {configuration.BaseCityCount:N0}</span>");
            }

            html.AppendLine("</div>");
            if (configuration?.LastCalculatedAt is not null)
            {
                html.AppendLine($"<p class=\"inline-note\" style=\"margin:10px 0 0\">Ultimo recalculo gravado: {configuration.LastCalculatedAt.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", PtBr)}</p>");
            }

            html.AppendLine("</form>");
            html.AppendLine("</div>");
        }

        if (result is not null)
        {
            var stateLoads = result.Cities
                .GroupBy(city => city.State)
                .ToDictionary(
                    group => group.Key,
                    group => new StateLoadSummary(
                        group.Sum(city => city.ExportContainers),
                        group.Sum(city => city.ImportContainers)),
                    StringComparer.OrdinalIgnoreCase);

            var discountRule = effectiveMode == DiscountMode.Flat ? "FLAT (R$)" : "Diferencial (%)";
            var discountValueText = effectiveMode == DiscountMode.Flat
                ? effectiveDiscount.ToString("C2", PtBr)
                : effectiveDiscount.ToString("0.####", PtBr);
            var printMapSvgZoomed = BuildPrintMapSvg(printMunicipalityMapSvg, zoomSteps: 3);

            if (activeTab == DashboardTab.Dashboard)
            {
                html.AppendLine("<div class=\"card no-print\"><div class=\"metrics\">");
                html.AppendLine($"<div class=\"metric\"><span>Municipios com carga</span><b>{result.TotalCities:N0}</b></div>");
                html.AppendLine($"<div class=\"metric\"><span>Vitorias Imetame (cidades)</span><b>{result.ImetameWinningCities:N0}</b></div>");
                html.AppendLine($"<div class=\"metric\"><span>Participacao Imetame (cidades)</span><b>{(result.ImetameCityShare * 100).ToString("0.0", PtBr)}%</b></div>");
                html.AppendLine($"<div class=\"metric\"><span>Participacao Imetame (cargas)</span><b>{(result.ImetameContainerShare * 100).ToString("0.0", PtBr)}%</b></div>");
                html.AppendLine("</div></div>");

                var defaultMapInfo = mapView == MapViewMode.Municipality
                    ? "Passe o mouse ou clique em um municipio para ver vencedor, diferenca para Imetame e containers."
                    : "Passe o mouse ou clique em um estado para ver o resumo.";

                html.AppendLine("<div class=\"layout no-print\">");
                html.AppendLine("<div class=\"card\">");
                html.AppendLine($"<h2>Mapa do Brasil - {Encode(mapView.ToDisplayName())}</h2>");
                if (!string.IsNullOrWhiteSpace(mapSubtitle))
                {
                    html.AppendLine($"<p class=\"map-sub\">{Encode(mapSubtitle)}</p>");
                }

                html.AppendLine($"<div class=\"map\" data-map-view=\"{mapView.ToQueryValue()}\">");
                html.AppendLine("<div class=\"map-toolbar\">");
                html.AppendLine("<button type=\"button\" class=\"map-btn map-zoom-in\" title=\"Zoom in\">+</button>");
                html.AppendLine("<button type=\"button\" class=\"map-btn map-zoom-out\" title=\"Zoom out\">-</button>");
                html.AppendLine("<button type=\"button\" class=\"map-btn map-zoom-reset\" title=\"Reset\">R</button>");
                html.AppendLine("</div>");
                html.AppendLine("<div class=\"map-canvas\">");
                html.AppendLine(mapSvg);
                html.AppendLine("</div>");
                html.AppendLine($"<div id=\"map-feature-info\" class=\"map-info\" data-default=\"{Encode(defaultMapInfo)}\"><b>Informacoes do mapa</b>{Encode(defaultMapInfo)}</div>");
                html.AppendLine(RenderLegend(mapView));
                html.AppendLine("</div>");
                html.AppendLine("</div>");

                html.AppendLine("<div class=\"card\">");
                html.AppendLine("<h2>Resumo por UF</h2>");
                html.AppendLine("<div class=\"table-box\"><table><thead><tr><th>UF</th><th>Vitorias Imetame</th><th>Total cidades</th><th>Indice</th><th>Rota dominante</th><th>Carga EXP</th><th>Carga IMP</th><th>Carga Total</th></tr></thead><tbody>");
                foreach (var state in result.States)
                {
                    stateLoads.TryGetValue(state.State, out var load);
                    html.AppendLine(
                        $"<tr><td>{Encode(state.State)}</td><td>{state.ImetameWinningCities:N0}</td><td>{state.TotalCities:N0}</td><td>{(state.AdvantageIndex * 100).ToString("0.0", PtBr)}%</td><td>{Encode(state.DominantRoute)}</td><td>{load.Export:N0}</td><td>{load.Import:N0}</td><td>{load.Total:N0}</td></tr>");
                }

                html.AppendLine("</tbody></table></div></div>");
                html.AppendLine("</div>");
            }

            var orderedCities = result.Cities
                .OrderBy(city => city.State, StringComparer.OrdinalIgnoreCase)
                .ThenBy(city => city.City, StringComparer.OrdinalIgnoreCase)
                .ToList();

            html.AppendLine("<div class=\"card no-print\">");
            html.AppendLine("<h2>Calculos gravados por municipio (SQLite)</h2>");
            html.AppendLine("<p class=\"count\">Exibindo <span id=\"cities-visible-count\"></span> de " + orderedCities.Count.ToString("N0", PtBr) + " registros.</p>");
            html.AppendLine("<div class=\"table-box\"><table id=\"cities-table\">");
            html.AppendLine("<thead>");
            html.AppendLine("<tr>");
            html.AppendLine("<th class=\"sortable\" data-type=\"text\">UF</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"text\">Zona</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"text\">Municipio</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"text\">Porto vencedor</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Dist. Rio</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Dist. Santos</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Dist. Imetame</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Custo Rio</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Custo Santos</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Custo Imetame</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Dif. Imetame x melhor concorrente</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Carga EXP</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Carga IMP</th>");
            html.AppendLine("<th class=\"sortable\" data-type=\"number\">Carga Total</th>");
            html.AppendLine("</tr>");
            html.AppendLine("<tr class=\"filters\">");
            for (var index = 0; index < 14; index++)
            {
                html.AppendLine($"<th><input type=\"text\" data-col=\"{index}\" placeholder=\"Filtrar\"/></th>");
            }

            html.AppendLine("</tr>");
            html.AppendLine("</thead>");
            html.AppendLine("<tbody>");
            foreach (var city in orderedCities)
            {
                html.AppendLine("<tr>");
                html.AppendLine(Cell(city.State, city.State));
                html.AppendLine(Cell(city.Zone, city.Zone));
                html.AppendLine(Cell(city.City, city.City));
                html.AppendLine(Cell(city.WinnerAll, city.WinnerAll));
                html.AppendLine(Cell(FormatDistance(city.RioDistance), Numeric(city.RioDistance)));
                html.AppendLine(Cell(FormatDistance(city.SantosDistance), Numeric(city.SantosDistance)));
                html.AppendLine(Cell(FormatDistance(city.ImetameDistance), Numeric(city.ImetameDistance)));
                html.AppendLine(Cell(FormatCurrency(city.RioTotal), Numeric(city.RioTotal)));
                html.AppendLine(Cell(FormatCurrency(city.SantosTotal), Numeric(city.SantosTotal)));
                html.AppendLine(Cell(FormatCurrency(city.ImetameTotal), Numeric(city.ImetameTotal)));
                html.AppendLine(Cell(FormatCurrency(city.DifferenceToBestOther), Numeric(city.DifferenceToBestOther)));
                html.AppendLine(Cell(city.ExportContainers.ToString("N0", PtBr), city.ExportContainers.ToString("0.######", Invariant)));
                html.AppendLine(Cell(city.ImportContainers.ToString("N0", PtBr), city.ImportContainers.ToString("0.######", Invariant)));
                html.AppendLine(Cell(city.TotalContainers.ToString("N0", PtBr), city.TotalContainers.ToString("0.######", Invariant)));
                html.AppendLine("</tr>");
            }

            html.AppendLine("</tbody></table></div>");
            html.AppendLine("</div>");

            if (activeTab == DashboardTab.Settings)
            {
                html.AppendLine("<div class=\"card no-print\">");
                html.AppendLine("<h2>Base de cidades (dados brutos no SQLite)</h2>");
                html.AppendLine("<p class=\"count\">Exibindo <span id=\"base-cities-visible-count\"></span> de " + cityBaseRecords.Count.ToString("N0", PtBr) + " registros.</p>");
                html.AppendLine("<div class=\"table-box\"><table id=\"base-cities-table\"><thead><tr>");
                html.AppendLine("<th class=\"sortable\" data-type=\"text\">UF</th><th class=\"sortable\" data-type=\"text\">Zona</th><th class=\"sortable\" data-type=\"text\">Municipio</th><th class=\"sortable\" data-type=\"number\">Dist. Rio</th><th class=\"sortable\" data-type=\"number\">Dist. Santos</th><th class=\"sortable\" data-type=\"number\">Dist. Imetame</th><th class=\"sortable\" data-type=\"number\">Carga EXP</th><th class=\"sortable\" data-type=\"number\">Carga IMP</th><th class=\"sortable\" data-type=\"number\">Carga Total</th>");
                html.AppendLine("</tr><tr class=\"filters\">");
                for (var index = 0; index < 9; index++)
                {
                    html.AppendLine($"<th><input type=\"text\" data-col=\"{index}\" placeholder=\"Filtrar\"/></th>");
                }

                html.AppendLine("</tr></thead><tbody>");
                foreach (var city in cityBaseRecords)
                {
                    html.AppendLine("<tr>");
                    html.AppendLine(Cell(city.State, city.State));
                    html.AppendLine(Cell(city.Zone, city.Zone));
                    html.AppendLine(Cell(city.City, city.City));
                    html.AppendLine(Cell(FormatDistance(city.RioDistance), Numeric(city.RioDistance)));
                    html.AppendLine(Cell(FormatDistance(city.SantosDistance), Numeric(city.SantosDistance)));
                    html.AppendLine(Cell(FormatDistance(city.ImetameDistance), Numeric(city.ImetameDistance)));
                    html.AppendLine(Cell(city.ExportContainers.ToString("N0", PtBr), city.ExportContainers.ToString("0.######", Invariant)));
                    html.AppendLine(Cell(city.ImportContainers.ToString("N0", PtBr), city.ImportContainers.ToString("0.######", Invariant)));
                    html.AppendLine(Cell(city.TotalContainers.ToString("N0", PtBr), city.TotalContainers.ToString("0.######", Invariant)));
                    html.AppendLine("</tr>");
                }

                html.AppendLine("</tbody></table></div>");
                html.AppendLine("</div>");
            }

            html.AppendLine("<div class=\"card print-only\">");
            html.AppendLine("<div class=\"print-report-header\">");
            html.AppendLine("<h1>Relatorio de Competitividade - Porto Imetame</h1>");
            html.AppendLine($"<div class=\"print-rule\">Regra de desconto: <b>{Encode(discountRule)}</b><br/>Valor do desconto: <b>{Encode(discountValueText)}</b></div>");
            html.AppendLine("</div>");
            html.AppendLine("<div class=\"print-metrics\">");
            html.AppendLine($"<div class=\"print-metric\"><span>Vitorias Imetame (cidades)</span><b>{result.ImetameWinningCities:N0}</b></div>");
            html.AppendLine($"<div class=\"print-metric\"><span>Participacao Imetame (cidades)</span><b>{(result.ImetameCityShare * 100).ToString("0.0", PtBr)}%</b></div>");
            html.AppendLine($"<div class=\"print-metric\"><span>Participacao Imetame (cargas)</span><b>{(result.ImetameContainerShare * 100).ToString("0.0", PtBr)}%</b></div>");
            html.AppendLine($"<div class=\"print-metric\"><span>Municipios com carga</span><b>{result.TotalCities:N0}</b></div>");
            html.AppendLine("</div>");
            html.AppendLine("<h2>Mapa de municipios ganhos</h2>");
            html.AppendLine("<div class=\"print-map\">");
            html.AppendLine(printMapSvgZoomed);
            html.AppendLine("</div>");
            html.AppendLine("<h2>Resumo por UF</h2>");
            html.AppendLine("<table><thead><tr><th>UF</th><th>Vitorias Imetame</th><th>Total cidades</th><th>Indice</th><th>Rota dominante</th><th>Carga EXP</th><th>Carga IMP</th><th>Carga Total</th></tr></thead><tbody>");
            foreach (var state in result.States)
            {
                stateLoads.TryGetValue(state.State, out var load);
                html.AppendLine(
                    $"<tr><td>{Encode(state.State)}</td><td>{state.ImetameWinningCities:N0}</td><td>{state.TotalCities:N0}</td><td>{(state.AdvantageIndex * 100).ToString("0.0", PtBr)}%</td><td>{Encode(state.DominantRoute)}</td><td>{load.Export:N0}</td><td>{load.Import:N0}</td><td>{load.Total:N0}</td></tr>");
            }

            html.AppendLine("</tbody></table>");
            html.AppendLine("</div>");

            html.AppendLine(RenderClientScript());
        }

        html.AppendLine("</main>");
        html.AppendLine("</body>");
        html.AppendLine("</html>");
        return html.ToString();
    }

    private static string RenderNumberCentInput(string name, string label, double value)
    {
        var encodedName = Encode(name);
        var encodedLabel = Encode(label);
        var encodedValue = value.ToString("0.######", Invariant);
        return $"<div><label for=\"{encodedName}\">{encodedLabel}</label><input id=\"{encodedName}\" name=\"{encodedName}\" type=\"number\" step=\"0.05\" value=\"{encodedValue}\" required/></div>";
    }


    private static string RenderNumberInput(string name, string label, double value)
    {
        var encodedName = Encode(name);
        var encodedLabel = Encode(label);
        var encodedValue = value.ToString("0.######", Invariant);
        return $"<div><label for=\"{encodedName}\">{encodedLabel}</label><input id=\"{encodedName}\" name=\"{encodedName}\" type=\"number\" step=\"1\" value=\"{encodedValue}\" required/></div>";
    }

    private static string RenderSelect(string name, string label, IEnumerable<(string Value, string Label, bool Selected)> options)
    {
        var encodedName = Encode(name);
        var encodedLabel = Encode(label);
        var builder = new StringBuilder();
        builder.Append($"<div><label for=\"{encodedName}\">{encodedLabel}</label><select id=\"{encodedName}\" name=\"{encodedName}\">");
        foreach (var option in options)
        {
            builder.Append($"<option value=\"{Encode(option.Value)}\" {(option.Selected ? "selected" : string.Empty)}>{Encode(option.Label)}</option>");
        }

        builder.Append("</select></div>");
        return builder.ToString();
    }

    private static string RenderLegend(MapViewMode mapView)
    {
        if (mapView == MapViewMode.Municipality)
        {
            return """
<div class="legend">
  <span class="legend-pill"><span class="dot" style="background:#2A9D62"></span>Imetame</span>
  <span class="legend-pill"><span class="dot" style="background:#E9A12A"></span>Santos</span>
  <span class="legend-pill"><span class="dot" style="background:#D55345"></span>Rio</span>
  <span class="legend-pill"><span class="dot" style="background:#D2D7CF"></span>Sem carga</span>
</div>
""";
        }

        return """
<div class="legend">
  <span>Menor vantagem</span>
  <div class="legend-bar"></div>
  <span>Maior vantagem</span>
</div>
""";
    }

    private static string RenderClientScript()
    {
        return """
<script>
(function () {
  const printBtn = document.getElementById('print-report-btn');
  if (printBtn) {
    printBtn.addEventListener('click', () => window.print());
  }

  const appliedModeInput = document.getElementById('appliedMode');
  const appliedDiscountInput = document.getElementById('appliedDiscount');
  const differentialInput = document.getElementById('differentialFactor');
  const flatInput = document.getElementById('flatDiscount');

  if (appliedModeInput && appliedDiscountInput && differentialInput && flatInput) {
    function currentSourceInput() {
      return appliedModeInput.value === 'f' ? flatInput : differentialInput;
    }

    function autoFillAppliedDiscount() {
      const source = currentSourceInput();
      if (!source) return;
      const value = (source.value || '').trim();
      if (value) {
        appliedDiscountInput.value = value;
      }
    }

    appliedModeInput.addEventListener('change', autoFillAppliedDiscount);
    differentialInput.addEventListener('change', () => {
      if (appliedModeInput.value === 'p') autoFillAppliedDiscount();
    });
    flatInput.addEventListener('change', () => {
      if (appliedModeInput.value === 'f') autoFillAppliedDiscount();
    });
  }

  function enableFilterAndSort(tableId, countId) {
    const table = document.getElementById(tableId);
    if (!table) return;

    const tbody = table.tBodies[0];
    if (!tbody) return;
    const allRows = Array.from(tbody.rows);
    const filterInputs = Array.from(table.querySelectorAll('thead .filters input'));
    const headers = Array.from(table.querySelectorAll('thead tr:first-child th.sortable'));
    const countEl = countId ? document.getElementById(countId) : null;
    let sortCol = -1;
    let sortDir = 1;

    function cellRaw(row, index) {
      const cell = row.cells[index];
      if (!cell) return '';
      return (cell.dataset.value || cell.textContent || '').trim();
    }

    function asNumber(value) {
      const parsed = Number.parseFloat(String(value).replace(',', '.'));
      return Number.isFinite(parsed) ? parsed : Number.POSITIVE_INFINITY;
    }

    function applyTable() {
      let rows = allRows.filter((row) => {
        for (const input of filterInputs) {
          const column = Number.parseInt(input.dataset.col, 10);
          const term = (input.value || '').toLowerCase().trim();
          if (!term) continue;
          const text = (row.cells[column]?.textContent || '').toLowerCase();
          if (!text.includes(term)) return false;
        }
        return true;
      });

      if (sortCol >= 0) {
        const type = headers[sortCol]?.dataset.type || 'text';
        rows.sort((a, b) => {
          const left = cellRaw(a, sortCol);
          const right = cellRaw(b, sortCol);
          if (type === 'number') {
            return (asNumber(left) - asNumber(right)) * sortDir;
          }
          return left.localeCompare(right, 'pt-BR', { sensitivity: 'base' }) * sortDir;
        });
      }

      tbody.innerHTML = '';
      for (const row of rows) {
        tbody.appendChild(row);
      }
      if (countEl) {
        countEl.textContent = rows.length.toLocaleString('pt-BR');
      }
    }

    headers.forEach((header, index) => {
      header.addEventListener('click', () => {
        if (sortCol === index) {
          sortDir *= -1;
        } else {
          sortCol = index;
          sortDir = 1;
        }
        applyTable();
      });
    });

    filterInputs.forEach((input) => input.addEventListener('input', applyTable));
    applyTable();
  }

  enableFilterAndSort('cities-table', 'cities-visible-count');
  enableFilterAndSort('base-cities-table', 'base-cities-visible-count');

  const mapRoot = document.querySelector('.map');
  const infoBox = document.getElementById('map-feature-info');
  if (!mapRoot || !infoBox) return;
  const svg = mapRoot.querySelector('svg');
  if (!svg) return;
  const content = svg.querySelector('#map-content');
  if (!content) return;
  const features = Array.from(svg.querySelectorAll('.map-feature'));
  const defaultText = infoBox.dataset.default || 'Passe o mouse no mapa.';

  let scale = 1;
  let tx = 0;
  let ty = 0;
  let dragging = false;
  let lastPoint = null;
  let lockedFeature = null;

  const minScale = 1;
  const maxScale = 12;

  function toSvgPoint(evt) {
    const pt = svg.createSVGPoint();
    pt.x = evt.clientX;
    pt.y = evt.clientY;
    const ctm = svg.getScreenCTM();
    return ctm ? pt.matrixTransform(ctm.inverse()) : { x: 0, y: 0 };
  }

  function clamp(v, min, max) {
    return Math.min(max, Math.max(min, v));
  }

  function applyTransform() {
    content.setAttribute('transform', `translate(${tx} ${ty}) scale(${scale})`);
  }

  function formatMoney(value) {
    if (value === null || value === undefined || value === '') return '-';
    const number = Number.parseFloat(value);
    if (!Number.isFinite(number)) return '-';
    return number.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
  }

  function formatCount(value) {
    if (value === null || value === undefined || value === '') return '-';
    const number = Number.parseFloat(value);
    if (!Number.isFinite(number) || number <= 0) return '-';
    return number.toLocaleString('pt-BR');
  }

  function showFeatureInfo(feature) {
    if (!feature) {
      infoBox.innerHTML = `<b>Informacoes do mapa</b>${defaultText}`;
      return;
    }
    const d = feature.dataset || {};
    if (d.kind === 'municipio') {
      const winner = d.winner || 'Sem vencedor';
      const diff = formatMoney(d.diff);
      const total = formatCount(d.containers);
      const exp = formatCount(d.export);
      const imp = formatCount(d.import);
      const origin = d.origin || '-';
      infoBox.innerHTML =
        `<b>${d.name || ''} - ${d.uf || ''}</b>` +
        `Vencedor: ${winner}<br/>` +
        `Diferenca para Imetame: ${diff}<br/>` +
        `Containers total: ${total} (EXP: ${exp}, IMP: ${imp})<br/>` +
        `Origem da cor: ${origin}`;
      return;
    }

    if (d.kind === 'uf') {
      const winner = d.winner || 'Sem dados';
      const containers = formatCount(d.containers);
      const idx = d.diff ? (Number.parseFloat(d.diff) * 100).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + '%' : '-';
      infoBox.innerHTML =
        `<b>${d.name || ''} (${d.uf || ''})</b>` +
        `Rota dominante: ${winner}<br/>` +
        `Indice: ${idx}<br/>` +
        `Containers totais: ${containers}`;
      return;
    }

    infoBox.innerHTML = `<b>Informacoes do mapa</b>${defaultText}`;
  }

  function selectFeature(feature) {
    features.forEach((item) => item.classList.remove('selected'));
    if (feature) {
      feature.classList.add('selected');
      lockedFeature = feature;
      showFeatureInfo(feature);
    } else {
      lockedFeature = null;
      showFeatureInfo(null);
    }
  }

  features.forEach((feature) => {
    feature.addEventListener('mouseenter', () => {
      if (!lockedFeature) showFeatureInfo(feature);
    });
    feature.addEventListener('mouseleave', () => {
      if (!lockedFeature) showFeatureInfo(null);
    });
    feature.addEventListener('click', (evt) => {
      evt.preventDefault();
      evt.stopPropagation();
      if (lockedFeature === feature) {
        selectFeature(null);
      } else {
        selectFeature(feature);
      }
    });
  });

  svg.addEventListener('click', () => selectFeature(null));

  svg.addEventListener('wheel', (evt) => {
    evt.preventDefault();
    const factor = evt.deltaY < 0 ? 1.15 : 0.87;
    const newScale = clamp(scale * factor, minScale, maxScale);
    if (newScale === scale) return;
    const p = toSvgPoint(evt);
    tx = p.x - ((p.x - tx) * (newScale / scale));
    ty = p.y - ((p.y - ty) * (newScale / scale));
    scale = newScale;
    applyTransform();
  }, { passive: false });

  svg.addEventListener('mousedown', (evt) => {
    dragging = true;
    lastPoint = toSvgPoint(evt);
    svg.style.cursor = 'grabbing';
  });

  window.addEventListener('mousemove', (evt) => {
    if (!dragging) return;
    const current = toSvgPoint(evt);
    tx += current.x - lastPoint.x;
    ty += current.y - lastPoint.y;
    lastPoint = current;
    applyTransform();
  });

  window.addEventListener('mouseup', () => {
    if (!dragging) return;
    dragging = false;
    svg.style.cursor = 'grab';
  });

  const zoomIn = mapRoot.querySelector('.map-zoom-in');
  const zoomOut = mapRoot.querySelector('.map-zoom-out');
  const zoomReset = mapRoot.querySelector('.map-zoom-reset');

  function zoomBy(factor) {
    const center = { x: svg.viewBox.baseVal.width / 2, y: svg.viewBox.baseVal.height / 2 };
    const newScale = clamp(scale * factor, minScale, maxScale);
    tx = center.x - ((center.x - tx) * (newScale / scale));
    ty = center.y - ((center.y - ty) * (newScale / scale));
    scale = newScale;
    applyTransform();
  }

  if (zoomIn) zoomIn.addEventListener('click', () => zoomBy(1.2));
  if (zoomOut) zoomOut.addEventListener('click', () => zoomBy(0.85));
  if (zoomReset) {
    zoomReset.addEventListener('click', () => {
      scale = 1;
      tx = 0;
      ty = 0;
      applyTransform();
      selectFeature(null);
    });
  }

  applyTransform();
  showFeatureInfo(null);
})();
</script>
""";
    }

    private static string Cell(string display, string? rawValue)
    {
        var encodedDisplay = Encode(display);
        var encodedRaw = Encode(rawValue ?? string.Empty);
        return $"<td data-value=\"{encodedRaw}\">{encodedDisplay}</td>";
    }

    private static string FormatCurrency(double? value) =>
        value is null ? "-" : value.Value.ToString("C2", PtBr);

    private static string FormatDistance(double? value) =>
        value is null ? "-" : value.Value.ToString("N0", PtBr);

    private static string Numeric(double? value) =>
        value?.ToString("0.######", Invariant) ?? string.Empty;

    private static string BuildPrintMapSvg(string svg, int zoomSteps)
    {
        if (string.IsNullOrWhiteSpace(svg) || zoomSteps <= 0)
        {
            return svg;
        }

        if (!TryGetViewBoxSize(svg, out var width, out var height))
        {
            return svg;
        }

        var scale = Math.Pow(1.2, zoomSteps);
        var tx = (width * (1d - scale)) / 2d;
        var ty = (height * (1d - scale)) / 2d;
        var transform = $"<g id=\"map-content\" transform=\"translate({tx.ToString("0.###", Invariant)} {ty.ToString("0.###", Invariant)}) scale({scale.ToString("0.###", Invariant)})\">";

        return svg.Replace("<g id=\"map-content\">", transform, StringComparison.Ordinal);
    }

    private static bool TryGetViewBoxSize(string svg, out double width, out double height)
    {
        width = 0;
        height = 0;
        var match = Regex.Match(svg, "viewBox\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            return false;
        }

        var parts = match.Groups[1].Value
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 4)
        {
            return false;
        }

        if (!double.TryParse(parts[2], NumberStyles.Float, Invariant, out width))
        {
            return false;
        }

        if (!double.TryParse(parts[3], NumberStyles.Float, Invariant, out height))
        {
            return false;
        }

        return width > 0 && height > 0;
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private readonly record struct StateLoadSummary(double Export, double Import)
    {
        public double Total => Export + Import;
    }
}
