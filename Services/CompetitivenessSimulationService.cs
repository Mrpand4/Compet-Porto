using System.Globalization;
using System.Text;
using CompetPorto.Web.Models;
using Microsoft.Data.Sqlite;

namespace CompetPorto.Web.Services;

public sealed class CompetitivenessSimulationService
{
    private const string FrontierSheet = "Fronteira de Competitividade";
    private const string ExportSheet = "Volume EXPORT por cidade";
    private const string ImportSheet = "Volume IMPORT por cidade";
    private const string BaseMapSheet = "Base Mapa Compete";
    private const double UnavailableDistanceThreshold = 1_000_000d;

    private readonly string _databasePath;
    private readonly string _defaultWorkbookPath;
    private readonly object _syncRoot = new();

    public CompetitivenessSimulationService(IWebHostEnvironment environment)
    {
        _databasePath = Path.Combine(environment.ContentRootPath, "Data", "competitividade.db");
        _defaultWorkbookPath = Path.Combine(environment.ContentRootPath, "Data", "Simulador.xlsx");
    }

    public SimulationResult Run(SimulationRequest request)
    {
        lock (_syncRoot)
        {
            using var connection = OpenConnection();
            var workbookPath = ResolveWorkbookPath(request.WorkbookPath);
            EnsureDatabaseInitialized(connection, workbookPath);

            var settings = LoadSettings(connection);
            var appliedMode = request.ModeOverride ?? settings.AppliedMode;
            var appliedDiscount = request.DiscountOverride ?? settings.AppliedDiscount;

            if (settings.AppliedMode != appliedMode ||
                !NearlyEqual(settings.AppliedDiscount, appliedDiscount) ||
                NeedsRecalculation(connection))
            {
                settings = settings with
                {
                    AppliedMode = appliedMode,
                    AppliedDiscount = appliedDiscount,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                SaveSettings(connection, settings);
                RecalculateAndPersist(connection, settings);
            }

            return BuildSimulationResult(connection, settings);
        }
    }

    public SimulationConfiguration GetConfiguration(string? workbookPathOverride = null)
    {
        lock (_syncRoot)
        {
            using var connection = OpenConnection();
            var workbookPath = ResolveWorkbookPath(workbookPathOverride);
            EnsureDatabaseInitialized(connection, workbookPath);

            var settings = LoadSettings(connection);
            var cityCount = ExecuteScalarInt(connection, "SELECT COUNT(*) FROM cities;");
            var lastCalculation = ReadLastCalculationAt(connection);

            return new SimulationConfiguration(
                settings.Parameters,
                settings.AppliedMode,
                settings.AppliedDiscount,
                _databasePath,
                lastCalculation,
                cityCount);
        }
    }

    public IReadOnlyList<CityBaseRecord> GetCityBaseRecords()
    {
        lock (_syncRoot)
        {
            using var connection = OpenConnection();
            EnsureDatabaseInitialized(connection, _defaultWorkbookPath);

            const string sql = """
SELECT id, state, zone, city, distance_rio, distance_santos, distance_imetame, export_containers, import_containers, default_state_radius
FROM cities
ORDER BY state, city;
""";

            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();

            var result = new List<CityBaseRecord>();
            while (reader.Read())
            {
                result.Add(new CityBaseRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    ReadNullableDouble(reader, 4),
                    ReadNullableDouble(reader, 5),
                    ReadNullableDouble(reader, 6),
                    reader.GetDouble(7),
                    reader.GetDouble(8),
                    reader.GetDouble(9)));
            }

            return result;
        }
    }

    public SimulationResult UpdateConfiguration(SimulationConfigurationUpdate update)
    {
        lock (_syncRoot)
        {
            using var connection = OpenConnection();
            EnsureDatabaseInitialized(connection, _defaultWorkbookPath);

            var existing = LoadSettings(connection);
            var parameters = BuildParametersFromUpdate(update);

            var settings = existing with
            {
                Parameters = parameters,
                AppliedMode = update.AppliedMode,
                AppliedDiscount = update.AppliedDiscount,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            SaveSettings(connection, settings);
            RecalculateAndPersist(connection, settings);
            return BuildSimulationResult(connection, settings);
        }
    }

    private WorkbookParameters BuildParametersFromUpdate(SimulationConfigurationUpdate update)
    {
        var truckEfficiency = update.TruckEfficiency <= 0 ? 1 : update.TruckEfficiency;
        var averageSpeed = update.AverageSpeed <= 0 ? 1 : update.AverageSpeed;

        return new WorkbookParameters(
            update.DieselSantos,
            update.DieselRio,
            update.DieselImetame,
            update.Depreciation,
            truckEfficiency,
            update.DifferentialFactor,
            update.FlatDiscount,
            update.DefaultMode,
            update.TireCost,
            update.MaintenanceCost,
            update.DriverHourlyCost,
            averageSpeed,
            update.AxleCount);
    }

    private static bool NearlyEqual(double left, double right) =>
        Math.Abs(left - right) <= 0.0000001;

    private string ResolveWorkbookPath(string? rawPath)
    {
        if (!string.IsNullOrWhiteSpace(rawPath))
        {
            return rawPath.Trim();
        }

        return _defaultWorkbookPath;
    }

    private SqliteConnection OpenConnection()
    {
        var dataDirectory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            Directory.CreateDirectory(dataDirectory);
        }

        var connection = new SqliteConnection($"Data Source={_databasePath}");
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        return connection;
    }

    private void EnsureDatabaseInitialized(SqliteConnection connection, string workbookPath)
    {
        CreateSchema(connection);

        var hasSettings = ExecuteScalarInt(connection, "SELECT COUNT(*) FROM simulation_settings;") > 0;
        var hasCities = ExecuteScalarInt(connection, "SELECT COUNT(*) FROM cities;") > 0;

        if (!hasSettings || !hasCities)
        {
            ImportWorkbookIntoDatabase(connection, workbookPath);
        }

        var settings = LoadSettings(connection);
        if (NeedsRecalculation(connection))
        {
            RecalculateAndPersist(connection, settings);
        }
    }

    private void CreateSchema(SqliteConnection connection)
    {
        const string sql = """
CREATE TABLE IF NOT EXISTS simulation_settings (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    diesel_santos REAL NOT NULL,
    diesel_rio REAL NOT NULL,
    diesel_imetame REAL NOT NULL,
    depreciation REAL NOT NULL,
    truck_efficiency REAL NOT NULL,
    differential_factor REAL NOT NULL,
    flat_discount REAL NOT NULL,
    default_mode TEXT NOT NULL,
    tire_cost REAL NOT NULL,
    maintenance_cost REAL NOT NULL,
    driver_hourly_cost REAL NOT NULL,
    average_speed REAL NOT NULL,
    axle_count REAL NOT NULL,
    applied_mode TEXT NOT NULL,
    applied_discount REAL NOT NULL,
    source_workbook TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS cities (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    state TEXT NOT NULL,
    zone TEXT NOT NULL,
    city TEXT NOT NULL,
    distance_rio REAL,
    distance_santos REAL,
    distance_imetame REAL,
    baseline_diesel_rio REAL,
    baseline_diesel_santos REAL,
    baseline_diesel_imetame REAL,
    export_containers REAL NOT NULL DEFAULT 0,
    import_containers REAL NOT NULL DEFAULT 0,
    default_state_radius REAL NOT NULL DEFAULT 50,
    normalized_city TEXT NOT NULL,
    UNIQUE (state, normalized_city)
);

CREATE TABLE IF NOT EXISTS city_calculations (
    city_id INTEGER PRIMARY KEY,
    rio_total REAL,
    santos_total REAL,
    imetame_total REAL,
    winner_all TEXT NOT NULL,
    winner_santos_vs_imetame TEXT NOT NULL,
    radius_all REAL NOT NULL,
    radius_santos_vs_imetame REAL NOT NULL,
    difference_to_best_other REAL,
    applied_mode TEXT NOT NULL,
    applied_discount REAL NOT NULL,
    calculated_at TEXT NOT NULL,
    FOREIGN KEY (city_id) REFERENCES cities(id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_cities_state ON cities(state);
CREATE INDEX IF NOT EXISTS ix_city_calculations_winner ON city_calculations(winner_all);
""";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private bool NeedsRecalculation(SqliteConnection connection)
    {
        var cityCount = ExecuteScalarInt(connection, "SELECT COUNT(*) FROM cities;");
        var calculationCount = ExecuteScalarInt(connection, "SELECT COUNT(*) FROM city_calculations;");
        return cityCount > 0 && cityCount != calculationCount;
    }

    private void ImportWorkbookIntoDatabase(SqliteConnection connection, string workbookPath)
    {
        if (!File.Exists(workbookPath))
        {
            throw new FileNotFoundException("A base inicial em XLSX nao foi encontrada para popular o banco SQLite.", workbookPath);
        }

        using var workbook = new XlsxWorkbook(workbookPath);
        var frontier = workbook.GetSheet(FrontierSheet);
        var exportByCity = ReadVolumeByCity(workbook.GetSheet(ExportSheet));
        var importByCity = ReadVolumeByCity(workbook.GetSheet(ImportSheet));
        var defaultRadiusByState = ReadDefaultRadiusByState(workbook.GetSheet(BaseMapSheet));

        var parameters = ReadParameters(frontier);
        var importedCities = ReadCityBaseRows(frontier, exportByCity, importByCity, defaultRadiusByState);
        var appliedMode = parameters.DefaultMode;
        var appliedDiscount = appliedMode == DiscountMode.Flat
            ? parameters.FlatDiscount
            : parameters.DifferentialFactor;

        var settings = new StoredSettings(
            parameters,
            appliedMode,
            appliedDiscount,
            workbookPath,
            DateTimeOffset.UtcNow);

        using var transaction = connection.BeginTransaction();

        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM city_calculations; DELETE FROM cities; DELETE FROM simulation_settings;";
            clear.ExecuteNonQuery();
        }

        SaveSettings(connection, settings, transaction);

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
INSERT INTO cities (
    state,
    zone,
    city,
    distance_rio,
    distance_santos,
    distance_imetame,
    baseline_diesel_rio,
    baseline_diesel_santos,
    baseline_diesel_imetame,
    export_containers,
    import_containers,
    default_state_radius,
    normalized_city)
VALUES (
    $state,
    $zone,
    $city,
    $distanceRio,
    $distanceSantos,
    $distanceImetame,
    $baselineRio,
    $baselineSantos,
    $baselineImetame,
    $exportContainers,
    $importContainers,
    $defaultStateRadius,
    $normalizedCity);
""";

            var state = insert.CreateParameter();
            state.ParameterName = "$state";
            insert.Parameters.Add(state);

            var zone = insert.CreateParameter();
            zone.ParameterName = "$zone";
            insert.Parameters.Add(zone);

            var city = insert.CreateParameter();
            city.ParameterName = "$city";
            insert.Parameters.Add(city);

            var distanceRio = insert.CreateParameter();
            distanceRio.ParameterName = "$distanceRio";
            insert.Parameters.Add(distanceRio);

            var distanceSantos = insert.CreateParameter();
            distanceSantos.ParameterName = "$distanceSantos";
            insert.Parameters.Add(distanceSantos);

            var distanceImetame = insert.CreateParameter();
            distanceImetame.ParameterName = "$distanceImetame";
            insert.Parameters.Add(distanceImetame);

            var baselineRio = insert.CreateParameter();
            baselineRio.ParameterName = "$baselineRio";
            insert.Parameters.Add(baselineRio);

            var baselineSantos = insert.CreateParameter();
            baselineSantos.ParameterName = "$baselineSantos";
            insert.Parameters.Add(baselineSantos);

            var baselineImetame = insert.CreateParameter();
            baselineImetame.ParameterName = "$baselineImetame";
            insert.Parameters.Add(baselineImetame);

            var exportContainers = insert.CreateParameter();
            exportContainers.ParameterName = "$exportContainers";
            insert.Parameters.Add(exportContainers);

            var importContainers = insert.CreateParameter();
            importContainers.ParameterName = "$importContainers";
            insert.Parameters.Add(importContainers);

            var defaultStateRadius = insert.CreateParameter();
            defaultStateRadius.ParameterName = "$defaultStateRadius";
            insert.Parameters.Add(defaultStateRadius);

            var normalizedCity = insert.CreateParameter();
            normalizedCity.ParameterName = "$normalizedCity";
            insert.Parameters.Add(normalizedCity);

            foreach (var row in importedCities)
            {
                state.Value = row.State;
                zone.Value = row.Zone;
                city.Value = row.City;
                distanceRio.Value = ToDbValue(row.RioDistance);
                distanceSantos.Value = ToDbValue(row.SantosDistance);
                distanceImetame.Value = ToDbValue(row.ImetameDistance);
                baselineRio.Value = ToDbValue(row.RioDieselBaseline);
                baselineSantos.Value = ToDbValue(row.SantosDieselBaseline);
                baselineImetame.Value = ToDbValue(row.ImetameDieselBaseline);
                exportContainers.Value = row.ExportContainers;
                importContainers.Value = row.ImportContainers;
                defaultStateRadius.Value = row.DefaultStateRadius;
                normalizedCity.Value = NormalizeCityName(row.City);

                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    private void RecalculateAndPersist(SqliteConnection connection, StoredSettings settings)
    {
        var cities = ReadCitiesFromDatabase(connection);
        var calculatedAt = DateTimeOffset.UtcNow;

        using var transaction = connection.BeginTransaction();

        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM city_calculations;";
            clear.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
INSERT INTO city_calculations (
    city_id,
    rio_total,
    santos_total,
    imetame_total,
    winner_all,
    winner_santos_vs_imetame,
    radius_all,
    radius_santos_vs_imetame,
    difference_to_best_other,
    applied_mode,
    applied_discount,
    calculated_at)
VALUES (
    $cityId,
    $rioTotal,
    $santosTotal,
    $imetameTotal,
    $winnerAll,
    $winnerSantosVsImetame,
    $radiusAll,
    $radiusSantosVsImetame,
    $differenceToBestOther,
    $appliedMode,
    $appliedDiscount,
    $calculatedAt);
""";

            var cityId = insert.CreateParameter();
            cityId.ParameterName = "$cityId";
            insert.Parameters.Add(cityId);

            var rioTotal = insert.CreateParameter();
            rioTotal.ParameterName = "$rioTotal";
            insert.Parameters.Add(rioTotal);

            var santosTotal = insert.CreateParameter();
            santosTotal.ParameterName = "$santosTotal";
            insert.Parameters.Add(santosTotal);

            var imetameTotal = insert.CreateParameter();
            imetameTotal.ParameterName = "$imetameTotal";
            insert.Parameters.Add(imetameTotal);

            var winnerAll = insert.CreateParameter();
            winnerAll.ParameterName = "$winnerAll";
            insert.Parameters.Add(winnerAll);

            var winnerSantosVsImetame = insert.CreateParameter();
            winnerSantosVsImetame.ParameterName = "$winnerSantosVsImetame";
            insert.Parameters.Add(winnerSantosVsImetame);

            var radiusAll = insert.CreateParameter();
            radiusAll.ParameterName = "$radiusAll";
            insert.Parameters.Add(radiusAll);

            var radiusSantosVsImetame = insert.CreateParameter();
            radiusSantosVsImetame.ParameterName = "$radiusSantosVsImetame";
            insert.Parameters.Add(radiusSantosVsImetame);

            var differenceToBestOther = insert.CreateParameter();
            differenceToBestOther.ParameterName = "$differenceToBestOther";
            insert.Parameters.Add(differenceToBestOther);

            var appliedMode = insert.CreateParameter();
            appliedMode.ParameterName = "$appliedMode";
            insert.Parameters.Add(appliedMode);

            var appliedDiscount = insert.CreateParameter();
            appliedDiscount.ParameterName = "$appliedDiscount";
            insert.Parameters.Add(appliedDiscount);

            var calculatedAtParameter = insert.CreateParameter();
            calculatedAtParameter.ParameterName = "$calculatedAt";
            insert.Parameters.Add(calculatedAtParameter);

            foreach (var city in cities)
            {
                var calculation = CalculateCity(city, settings.Parameters, settings.AppliedMode, settings.AppliedDiscount);

                cityId.Value = city.Id;
                rioTotal.Value = ToDbValue(calculation.RioTotal);
                santosTotal.Value = ToDbValue(calculation.SantosTotal);
                imetameTotal.Value = ToDbValue(calculation.ImetameTotal);
                winnerAll.Value = calculation.WinnerAll;
                winnerSantosVsImetame.Value = calculation.WinnerSantosVsImetame;
                radiusAll.Value = calculation.RadiusAll;
                radiusSantosVsImetame.Value = calculation.RadiusSantosVsImetame;
                differenceToBestOther.Value = ToDbValue(calculation.DifferenceToBestOther);
                appliedMode.Value = settings.AppliedMode.ToQueryValue();
                appliedDiscount.Value = settings.AppliedDiscount;
                calculatedAtParameter.Value = calculatedAt.ToString("o", CultureInfo.InvariantCulture);

                insert.ExecuteNonQuery();
            }
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
UPDATE simulation_settings
SET updated_at = $updatedAt,
    applied_mode = $appliedMode,
    applied_discount = $appliedDiscount
WHERE id = 1;
""";
            update.Parameters.AddWithValue("$updatedAt", calculatedAt.ToString("o", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$appliedMode", settings.AppliedMode.ToQueryValue());
            update.Parameters.AddWithValue("$appliedDiscount", settings.AppliedDiscount);
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private List<StoredCityRow> ReadCitiesFromDatabase(SqliteConnection connection)
    {
        const string sql = """
SELECT id, state, zone, city, distance_rio, distance_santos, distance_imetame, baseline_diesel_rio, baseline_diesel_santos, baseline_diesel_imetame, export_containers, import_containers, default_state_radius
FROM cities
ORDER BY state, city;
""";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();

        var result = new List<StoredCityRow>();
        while (reader.Read())
        {
            result.Add(new StoredCityRow(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                ReadNullableDouble(reader, 4),
                ReadNullableDouble(reader, 5),
                ReadNullableDouble(reader, 6),
                ReadNullableDouble(reader, 7),
                ReadNullableDouble(reader, 8),
                ReadNullableDouble(reader, 9),
                reader.GetDouble(10),
                reader.GetDouble(11),
                reader.GetDouble(12)));
        }

        return result;
    }

    private SimulationResult BuildSimulationResult(SqliteConnection connection, StoredSettings settings)
    {
        const string sql = """
SELECT
    c.state,
    c.zone,
    c.city,
    c.distance_rio,
    c.distance_santos,
    c.distance_imetame,
    calc.rio_total,
    calc.santos_total,
    calc.imetame_total,
    calc.winner_all,
    calc.winner_santos_vs_imetame,
    c.default_state_radius,
    calc.radius_all,
    calc.radius_santos_vs_imetame,
    calc.difference_to_best_other,
    c.export_containers,
    c.import_containers
FROM cities c
INNER JOIN city_calculations calc ON calc.city_id = c.id
ORDER BY c.state, c.city;
""";

        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();

        var cities = new List<CityResult>();
        while (reader.Read())
        {
            cities.Add(new CityResult(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ReadNullableDouble(reader, 3),
                ReadNullableDouble(reader, 4),
                ReadNullableDouble(reader, 5),
                ReadNullableDouble(reader, 6),
                ReadNullableDouble(reader, 7),
                ReadNullableDouble(reader, 8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetDouble(11),
                reader.GetDouble(12),
                reader.GetDouble(13),
                ReadNullableDouble(reader, 14),
                reader.GetDouble(15),
                reader.GetDouble(16)));
        }

        var states = BuildStateSummary(cities);

        return new SimulationResult(
            settings.SourceWorkbook,
            settings.Parameters,
            settings.AppliedMode,
            settings.AppliedDiscount,
            cities,
            states);
    }

    private static double? ReadNullableDouble(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetDouble(index);

    private static object ToDbValue(double? value) => value is null ? DBNull.Value : value.Value;

    private static int ExecuteScalarInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = command.ExecuteScalar();
        if (result is null || result is DBNull)
        {
            return 0;
        }

        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private DateTimeOffset? ReadLastCalculationAt(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(calculated_at) FROM city_calculations;";
        var raw = command.ExecuteScalar()?.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private StoredSettings LoadSettings(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
SELECT diesel_santos, diesel_rio, diesel_imetame, depreciation, truck_efficiency, differential_factor, flat_discount, default_mode, tire_cost, maintenance_cost, driver_hourly_cost, average_speed, axle_count, applied_mode, applied_discount, source_workbook, updated_at
FROM simulation_settings
WHERE id = 1;
""";

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("Configuracao do simulador nao encontrada no banco SQLite.");
        }

        var defaultMode = DiscountModeExtensions.Parse(reader.GetString(7), DiscountMode.Percentage);
        var appliedMode = DiscountModeExtensions.Parse(reader.GetString(13), defaultMode);

        var parameters = new WorkbookParameters(
            reader.GetDouble(0),
            reader.GetDouble(1),
            reader.GetDouble(2),
            reader.GetDouble(3),
            reader.GetDouble(4),
            reader.GetDouble(5),
            reader.GetDouble(6),
            defaultMode,
            reader.GetDouble(8),
            reader.GetDouble(9),
            reader.GetDouble(10),
            reader.GetDouble(11),
            reader.GetDouble(12));

        var updatedRaw = reader.GetString(16);
        var updatedAt = DateTimeOffset.TryParse(updatedRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;

        return new StoredSettings(
            parameters,
            appliedMode,
            reader.GetDouble(14),
            reader.GetString(15),
            updatedAt);
    }

    private void SaveSettings(SqliteConnection connection, StoredSettings settings, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
INSERT INTO simulation_settings (
    id,
    diesel_santos,
    diesel_rio,
    diesel_imetame,
    depreciation,
    truck_efficiency,
    differential_factor,
    flat_discount,
    default_mode,
    tire_cost,
    maintenance_cost,
    driver_hourly_cost,
    average_speed,
    axle_count,
    applied_mode,
    applied_discount,
    source_workbook,
    updated_at)
VALUES (
    1,
    $dieselSantos,
    $dieselRio,
    $dieselImetame,
    $depreciation,
    $truckEfficiency,
    $differentialFactor,
    $flatDiscount,
    $defaultMode,
    $tireCost,
    $maintenanceCost,
    $driverHourlyCost,
    $averageSpeed,
    $axleCount,
    $appliedMode,
    $appliedDiscount,
    $sourceWorkbook,
    $updatedAt)
ON CONFLICT(id) DO UPDATE SET
    diesel_santos = excluded.diesel_santos,
    diesel_rio = excluded.diesel_rio,
    diesel_imetame = excluded.diesel_imetame,
    depreciation = excluded.depreciation,
    truck_efficiency = excluded.truck_efficiency,
    differential_factor = excluded.differential_factor,
    flat_discount = excluded.flat_discount,
    default_mode = excluded.default_mode,
    tire_cost = excluded.tire_cost,
    maintenance_cost = excluded.maintenance_cost,
    driver_hourly_cost = excluded.driver_hourly_cost,
    average_speed = excluded.average_speed,
    axle_count = excluded.axle_count,
    applied_mode = excluded.applied_mode,
    applied_discount = excluded.applied_discount,
    source_workbook = excluded.source_workbook,
    updated_at = excluded.updated_at;
""";

        command.Parameters.AddWithValue("$dieselSantos", settings.Parameters.DieselSantos);
        command.Parameters.AddWithValue("$dieselRio", settings.Parameters.DieselRio);
        command.Parameters.AddWithValue("$dieselImetame", settings.Parameters.DieselImetame);
        command.Parameters.AddWithValue("$depreciation", settings.Parameters.Depreciation);
        command.Parameters.AddWithValue("$truckEfficiency", settings.Parameters.TruckEfficiency <= 0 ? 1 : settings.Parameters.TruckEfficiency);
        command.Parameters.AddWithValue("$differentialFactor", settings.Parameters.DifferentialFactor);
        command.Parameters.AddWithValue("$flatDiscount", settings.Parameters.FlatDiscount);
        command.Parameters.AddWithValue("$defaultMode", settings.Parameters.DefaultMode.ToQueryValue());
        command.Parameters.AddWithValue("$tireCost", settings.Parameters.TireCost);
        command.Parameters.AddWithValue("$maintenanceCost", settings.Parameters.MaintenanceCost);
        command.Parameters.AddWithValue("$driverHourlyCost", settings.Parameters.DriverHourlyCost);
        command.Parameters.AddWithValue("$averageSpeed", settings.Parameters.AverageSpeed <= 0 ? 1 : settings.Parameters.AverageSpeed);
        command.Parameters.AddWithValue("$axleCount", settings.Parameters.AxleCount);
        command.Parameters.AddWithValue("$appliedMode", settings.AppliedMode.ToQueryValue());
        command.Parameters.AddWithValue("$appliedDiscount", settings.AppliedDiscount);
        command.Parameters.AddWithValue("$sourceWorkbook", settings.SourceWorkbook);
        command.Parameters.AddWithValue("$updatedAt", settings.UpdatedAt.ToString("o", CultureInfo.InvariantCulture));

        command.ExecuteNonQuery();
    }

    private static WorkbookParameters ReadParameters(SheetData frontier)
    {
        var dieselSantos = frontier.GetNumber("D1") ?? 0;
        var dieselRio = frontier.GetNumber("D2") ?? 0;
        var dieselImetame = frontier.GetNumber("D3") ?? 0;
        var depreciation = frontier.GetNumber("D5") ?? 0;
        var truckEfficiency = frontier.GetNumber("G1") ?? 1;
        var differentialFactor = frontier.GetNumber("G2") ?? 1;
        var flatDiscount = frontier.GetNumber("J2") ?? 0;
        var modeRaw = frontier.GetText("J3");
        var defaultMode = DiscountModeExtensions.Parse(modeRaw, DiscountMode.Percentage);
        var tireCost = frontier.GetNumber("G3") ?? 0;
        var maintenanceCost = frontier.GetNumber("G4") ?? 0;
        var driverHourlyCost = frontier.GetNumber("J4") ?? 0;
        var averageSpeed = frontier.GetNumber("J5") ?? 1;
        var axleCount = frontier.GetNumber("N1") ?? 0;

        if (truckEfficiency <= 0)
        {
            truckEfficiency = 1;
        }

        if (averageSpeed <= 0)
        {
            averageSpeed = 1;
        }

        return new WorkbookParameters(
            dieselSantos,
            dieselRio,
            dieselImetame,
            depreciation,
            truckEfficiency,
            differentialFactor,
            flatDiscount,
            defaultMode,
            tireCost,
            maintenanceCost,
            driverHourlyCost,
            averageSpeed,
            axleCount);
    }

    private static Dictionary<string, double> ReadVolumeByCity(SheetData sheet)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (var row = 4; row <= sheet.MaxRow; row++)
        {
            var city = sheet.GetText(row, 3);
            if (string.IsNullOrWhiteSpace(city))
            {
                continue;
            }

            var quantity = sheet.GetNumber(row, 4) ?? 0;
            var key = NormalizeCityName(city);
            if (map.TryGetValue(key, out var existing))
            {
                map[key] = existing + quantity;
            }
            else
            {
                map[key] = quantity;
            }
        }

        return map;
    }

    private static Dictionary<string, double> ReadDefaultRadiusByState(SheetData baseMapSheet)
    {
        var defaults = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (var col = 4; col <= baseMapSheet.MaxCol; col++)
        {
            var state = baseMapSheet.GetText(1, col)?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(state))
            {
                continue;
            }

            var radius = baseMapSheet.GetNumber(2, col);
            if (radius is null)
            {
                continue;
            }

            defaults[state] = radius.Value;
        }

        return defaults;
    }

    private static List<ImportCityRow> ReadCityBaseRows(
        SheetData frontier,
        Dictionary<string, double> exportByCity,
        Dictionary<string, double> importByCity,
        Dictionary<string, double> defaultRadiusByState)
    {
        var rows = new Dictionary<string, ImportCityRow>(StringComparer.OrdinalIgnoreCase);
        var emptyRowStreak = 0;

        for (var row = 9; row <= frontier.MaxRow; row++)
        {
            var state = frontier.GetText(row, 2)?.Trim().ToUpperInvariant() ?? string.Empty;
            var zone = frontier.GetText(row, 3)?.Trim() ?? string.Empty;
            var city = frontier.GetText(row, 4)?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(state) && string.IsNullOrWhiteSpace(city))
            {
                emptyRowStreak++;
                if (emptyRowStreak >= 40)
                {
                    break;
                }

                continue;
            }

            emptyRowStreak = 0;
            if (string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(city))
            {
                continue;
            }

            var rioDistance = frontier.GetNumber(row, 5);
            var santosDistance = frontier.GetNumber(row, 6);
            var imetameDistance = frontier.GetNumber(row, 7);

            if (rioDistance is null && santosDistance is null && imetameDistance is null)
            {
                continue;
            }

            var rioDieselBaseline = frontier.GetNumber(row, 11);
            var santosDieselBaseline = frontier.GetNumber(row, 12);
            var imetameDieselBaseline = frontier.GetNumber(row, 13);

            var cityKey = NormalizeCityName(city);
            var exportContainers = exportByCity.TryGetValue(cityKey, out var exp)
                ? exp
                : (frontier.GetNumber(row, 22) ?? 0);
            var importContainers = importByCity.TryGetValue(cityKey, out var imp)
                ? imp
                : (frontier.GetNumber(row, 23) ?? 0);

            var defaultRadius = defaultRadiusByState.TryGetValue(state, out var stateRadius)
                ? stateRadius
                : 50d;

            var rowKey = $"{state}|{cityKey}";
            if (rows.TryGetValue(rowKey, out var existing))
            {
                rows[rowKey] = existing with
                {
                    Zone = string.IsNullOrWhiteSpace(existing.Zone) ? zone : existing.Zone,
                    RioDistance = existing.RioDistance ?? rioDistance,
                    SantosDistance = existing.SantosDistance ?? santosDistance,
                    ImetameDistance = existing.ImetameDistance ?? imetameDistance,
                    RioDieselBaseline = existing.RioDieselBaseline ?? rioDieselBaseline,
                    SantosDieselBaseline = existing.SantosDieselBaseline ?? santosDieselBaseline,
                    ImetameDieselBaseline = existing.ImetameDieselBaseline ?? imetameDieselBaseline,
                    ExportContainers = existing.ExportContainers + exportContainers,
                    ImportContainers = existing.ImportContainers + importContainers
                };
                continue;
            }

            rows[rowKey] = new ImportCityRow(
                state,
                zone,
                city,
                rioDistance,
                santosDistance,
                imetameDistance,
                rioDieselBaseline,
                santosDieselBaseline,
                imetameDieselBaseline,
                exportContainers,
                importContainers,
                defaultRadius);
        }

        return rows.Values
            .OrderBy(x => x.State, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.City, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static CalculatedCityRow CalculateCity(
        StoredCityRow city,
        WorkbookParameters parameters,
        DiscountMode mode,
        double discountValue)
    {
        var rioToll = DeriveTollComponent(city.RioDistance, city.RioDieselBaseline, parameters.DieselRio, parameters);
        var santosToll = DeriveTollComponent(city.SantosDistance, city.SantosDieselBaseline, parameters.DieselSantos, parameters);
        var imetameToll = DeriveTollComponent(city.ImetameDistance, city.ImetameDieselBaseline, parameters.DieselImetame, parameters);

        var rioTotal = CalculateRouteTotal(city.RioDistance, parameters.DieselRio, rioToll, parameters);
        var santosTotal = CalculateRouteTotal(city.SantosDistance, parameters.DieselSantos, santosToll, parameters);
        var imetameTotal = CalculateRouteTotal(city.ImetameDistance, parameters.DieselImetame, imetameToll, parameters);

        var winnerAll = DetermineWinnerAll(rioTotal, santosTotal, imetameTotal, mode, discountValue);
        var winnerSantosVsImetame = DetermineWinnerSantosVsImetame(
            winnerAll,
            santosTotal,
            imetameTotal,
            mode,
            discountValue);

        var radiusAll = winnerAll == RouteNames.Imetame ? 200d : city.DefaultStateRadius;
        var radiusSantosVsImetame = winnerSantosVsImetame == RouteNames.Imetame ? 200d : city.DefaultStateRadius;

        var bestOther = MinExcludingImetame(rioTotal, santosTotal);
        double? differenceToBestOther = bestOther is null || imetameTotal is null
            ? null
            : imetameTotal.Value - bestOther.Value;

        return new CalculatedCityRow(
            rioTotal,
            santosTotal,
            imetameTotal,
            winnerAll,
            winnerSantosVsImetame,
            radiusAll,
            radiusSantosVsImetame,
            differenceToBestOther);
    }

    private static List<StateSummary> BuildStateSummary(IReadOnlyList<CityResult> cities)
    {
        return cities
            .GroupBy(city => city.State)
            .Select(group =>
            {
                var totalCities = group.Count();
                var imetameCities = group.Count(x => x.WinnerAll == RouteNames.Imetame);
                var santosCities = group.Count(x => x.WinnerAll == RouteNames.Santos);
                var rioCities = group.Count(x => x.WinnerAll == RouteNames.Rio);

                var totalContainers = group.Sum(x => x.TotalContainers);
                var imetameContainers = group
                    .Where(x => x.WinnerAll == RouteNames.Imetame)
                    .Sum(x => x.TotalContainers);

                var cityShare = totalCities == 0 ? 0 : imetameCities / (double)totalCities;
                var containerShare = totalContainers <= 0 ? 0 : imetameContainers / totalContainers;
                var advantageIndex = totalContainers > 0 ? containerShare : cityShare;

                var dominantRoute = DetermineDominantRoute(imetameCities, santosCities, rioCities);
                return new StateSummary(
                    group.Key,
                    totalCities,
                    imetameCities,
                    santosCities,
                    rioCities,
                    totalContainers,
                    imetameContainers,
                    advantageIndex,
                    dominantRoute);
            })
            .OrderByDescending(x => x.AdvantageIndex)
            .ThenBy(x => x.State, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string DetermineWinnerAll(
        double? rioTotal,
        double? santosTotal,
        double? imetameTotal,
        DiscountMode mode,
        double discountValue)
    {
        if (ImetameIsAdvantageousAgainstBoth(imetameTotal, rioTotal, santosTotal, mode, discountValue))
        {
            return RouteNames.Imetame;
        }

        return SelectCheapestRoute(rioTotal, santosTotal, imetameTotal);
    }

    private static string DetermineWinnerSantosVsImetame(
        string winnerAll,
        double? santosTotal,
        double? imetameTotal,
        DiscountMode mode,
        double discountValue)
    {
        if (winnerAll == RouteNames.Imetame || winnerAll == RouteNames.Santos)
        {
            return winnerAll;
        }

        if (ImetameBeats(imetameTotal, santosTotal, mode, discountValue))
        {
            return RouteNames.Imetame;
        }

        return SelectCheapestRoute(null, santosTotal, imetameTotal);
    }

    private static bool ImetameIsAdvantageousAgainstBoth(
        double? imetameTotal,
        double? rioTotal,
        double? santosTotal,
        DiscountMode mode,
        double discountValue)
    {
        if (imetameTotal is null)
        {
            return false;
        }

        return ImetameBeats(imetameTotal, rioTotal, mode, discountValue) &&
               ImetameBeats(imetameTotal, santosTotal, mode, discountValue);
    }

    private static bool ImetameBeats(
        double? imetameTotal,
        double? competitorTotal,
        DiscountMode mode,
        double discountValue)
    {
        if (imetameTotal is null)
        {
            return false;
        }

        if (competitorTotal is null)
        {
            return true;
        }

        return mode == DiscountMode.Flat
            ? imetameTotal.Value < competitorTotal.Value + discountValue
            : imetameTotal.Value < competitorTotal.Value * discountValue;
    }

    private static string SelectCheapestRoute(double? rioTotal, double? santosTotal, double? imetameTotal)
    {
        var candidates = new List<(string Route, double Value)>();
        if (rioTotal is not null)
        {
            candidates.Add((RouteNames.Rio, rioTotal.Value));
        }

        if (santosTotal is not null)
        {
            candidates.Add((RouteNames.Santos, santosTotal.Value));
        }

        if (imetameTotal is not null)
        {
            candidates.Add((RouteNames.Imetame, imetameTotal.Value));
        }

        if (candidates.Count == 0)
        {
            return RouteNames.Santos;
        }

        return candidates.OrderBy(x => x.Value).First().Route;
    }

    private static string DetermineDominantRoute(int imetameCities, int santosCities, int rioCities)
    {
        var scores = new Dictionary<string, int>
        {
            [RouteNames.Imetame] = imetameCities,
            [RouteNames.Santos] = santosCities,
            [RouteNames.Rio] = rioCities
        };

        return scores
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key == RouteNames.Imetame ? 0 : x.Key == RouteNames.Santos ? 1 : 2)
            .First()
            .Key;
    }

    private static double? DeriveTollComponent(
        double? distance,
        double? baselineDiesel,
        double dieselPrice,
        WorkbookParameters parameters)
    {
        if (distance is null || baselineDiesel is null || IsUnavailable(distance.Value))
        {
            return 0;
        }

        if (parameters.AxleCount <= 0)
        {
            return 0;
        }

        var dieselComponent = (distance.Value / parameters.TruckEfficiency) * dieselPrice;
        var toll = (baselineDiesel.Value - dieselComponent) / parameters.AxleCount;
        if (double.IsNaN(toll) || double.IsInfinity(toll))
        {
            return 0;
        }

        return Math.Max(0, toll);
    }

    private static double? CalculateRouteTotal(
        double? distance,
        double dieselPrice,
        double? tollPerAxle,
        WorkbookParameters parameters)
    {
        if (distance is null || IsUnavailable(distance.Value))
        {
            return null;
        }

        var maintenance = distance.Value * (parameters.TireCost + parameters.MaintenanceCost);
        var diesel = (distance.Value / parameters.TruckEfficiency) * dieselPrice;
        var toll = parameters.AxleCount * (tollPerAxle ?? 0);
        var labor = (distance.Value / parameters.AverageSpeed) * (parameters.DriverHourlyCost + parameters.Depreciation);

        return maintenance + diesel + toll + labor;
    }

    private static double? MinExcludingImetame(double? rioTotal, double? santosTotal)
    {
        if (rioTotal is null && santosTotal is null)
        {
            return null;
        }

        if (rioTotal is null)
        {
            return santosTotal;
        }

        if (santosTotal is null)
        {
            return rioTotal;
        }

        return Math.Min(rioTotal.Value, santosTotal.Value);
    }

    private static bool IsUnavailable(double distance) =>
        distance <= 0 || distance >= UnavailableDistanceThreshold;

    private static string NormalizeCityName(string city)
    {
        var normalized = city.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch) || char.IsWhiteSpace(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private sealed record StoredSettings(
        WorkbookParameters Parameters,
        DiscountMode AppliedMode,
        double AppliedDiscount,
        string SourceWorkbook,
        DateTimeOffset UpdatedAt);

    private sealed record ImportCityRow(
        string State,
        string Zone,
        string City,
        double? RioDistance,
        double? SantosDistance,
        double? ImetameDistance,
        double? RioDieselBaseline,
        double? SantosDieselBaseline,
        double? ImetameDieselBaseline,
        double ExportContainers,
        double ImportContainers,
        double DefaultStateRadius);

    private sealed record StoredCityRow(
        int Id,
        string State,
        string Zone,
        string City,
        double? RioDistance,
        double? SantosDistance,
        double? ImetameDistance,
        double? RioDieselBaseline,
        double? SantosDieselBaseline,
        double? ImetameDieselBaseline,
        double ExportContainers,
        double ImportContainers,
        double DefaultStateRadius);

    private sealed record CalculatedCityRow(
        double? RioTotal,
        double? SantosTotal,
        double? ImetameTotal,
        string WinnerAll,
        string WinnerSantosVsImetame,
        double RadiusAll,
        double RadiusSantosVsImetame,
        double? DifferenceToBestOther);
}
