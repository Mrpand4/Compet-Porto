using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using CompetPorto.Web.Models;

namespace CompetPorto.Web.Services;

public sealed class XlsxWorkbook : IDisposable
{
    private static readonly XNamespace SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelationshipNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationshipNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly FileStream _stream;
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, string> _sheetPathByName;
    private readonly List<string> _sharedStrings;
    private readonly Dictionary<string, SheetData> _sheetCache = new(StringComparer.OrdinalIgnoreCase);

    public XlsxWorkbook(string workbookPath)
    {
        _stream = File.Open(workbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _archive = new ZipArchive(_stream, ZipArchiveMode.Read);
        _sharedStrings = LoadSharedStrings();
        _sheetPathByName = LoadSheetPaths();
    }

    public SheetData GetSheet(string sheetName)
    {
        if (_sheetCache.TryGetValue(sheetName, out var cached))
        {
            return cached;
        }

        if (!_sheetPathByName.TryGetValue(sheetName, out var sheetPath))
        {
            throw new InvalidOperationException($"A aba '{sheetName}' não foi encontrada na planilha.");
        }

        var sheet = LoadSheet(sheetPath);
        _sheetCache[sheetName] = sheet;
        return sheet;
    }

    public void Dispose()
    {
        _archive.Dispose();
        _stream.Dispose();
    }

    private Dictionary<string, string> LoadSheetPaths()
    {
        var workbook = LoadXml("xl/workbook.xml");
        var workbookRels = LoadXml("xl/_rels/workbook.xml.rels");

        var relationshipTargets = workbookRels.Root?
            .Elements(PackageRelationshipNs + "Relationship")
            .Where(x => string.Equals(
                x.Attribute("Type")?.Value,
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet",
                StringComparison.OrdinalIgnoreCase))
            .ToDictionary(
                x => x.Attribute("Id")?.Value ?? string.Empty,
                x => x.Attribute("Target")?.Value ?? string.Empty,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sheets = workbook.Root?
            .Element(SpreadsheetNs + "sheets")?
            .Elements(SpreadsheetNs + "sheet")
            ?? Enumerable.Empty<XElement>();

        foreach (var sheet in sheets)
        {
            var name = sheet.Attribute("name")?.Value;
            var relationshipId = sheet.Attribute(RelationshipNs + "id")?.Value;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(relationshipId))
            {
                continue;
            }

            if (!relationshipTargets.TryGetValue(relationshipId, out var target) || string.IsNullOrWhiteSpace(target))
            {
                continue;
            }

            map[name] = NormalizeWorksheetPath(target);
        }

        return map;
    }

    private List<string> LoadSharedStrings()
    {
        var entry = _archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
        {
            return [];
        }

        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        var items = document.Root?
            .Elements(SpreadsheetNs + "si")
            .Select(si => string.Concat(si.Descendants(SpreadsheetNs + "t").Select(x => x.Value)))
            .ToList()
            ?? [];

        return items;
    }

    private SheetData LoadSheet(string sheetPath)
    {
        var document = LoadXml(sheetPath);
        var cells = new Dictionary<(int Row, int Col), CellData>();
        var maxRow = 0;
        var maxCol = 0;

        var worksheetCells = document.Root?
            .Element(SpreadsheetNs + "sheetData")?
            .Descendants(SpreadsheetNs + "c")
            ?? Enumerable.Empty<XElement>();

        foreach (var cell in worksheetCells)
        {
            var reference = cell.Attribute("r")?.Value;
            if (string.IsNullOrWhiteSpace(reference))
            {
                continue;
            }

            var (row, col) = ParseCellReference(reference);
            if (row <= 0 || col <= 0)
            {
                continue;
            }

            var formula = cell.Element(SpreadsheetNs + "f")?.Value;
            var type = cell.Attribute("t")?.Value;
            var rawValue = cell.Element(SpreadsheetNs + "v")?.Value;
            var value = ResolveCellValue(cell, type, rawValue);

            cells[(row, col)] = new CellData(value, formula);
            maxRow = Math.Max(maxRow, row);
            maxCol = Math.Max(maxCol, col);
        }

        return new SheetData(cells, maxRow, maxCol);
    }

    private XDocument LoadXml(string entryPath)
    {
        var entry = _archive.GetEntry(entryPath);
        if (entry is null)
        {
            throw new InvalidOperationException($"Arquivo interno '{entryPath}' não encontrado no XLSX.");
        }

        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    private string ResolveCellValue(XElement cell, string? type, string? rawValue)
    {
        if (string.Equals(type, "s", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sharedStringIndex) &&
                sharedStringIndex >= 0 &&
                sharedStringIndex < _sharedStrings.Count)
            {
                return _sharedStrings[sharedStringIndex];
            }

            return string.Empty;
        }

        if (string.Equals(type, "inlineStr", StringComparison.OrdinalIgnoreCase))
        {
            return string.Concat(cell.Descendants(SpreadsheetNs + "t").Select(x => x.Value));
        }

        if (string.Equals(type, "b", StringComparison.OrdinalIgnoreCase))
        {
            return rawValue == "1" ? "TRUE" : "FALSE";
        }

        return rawValue ?? string.Empty;
    }

    private static string NormalizeWorksheetPath(string target)
    {
        var normalized = target.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal))
        {
            return normalized.TrimStart('/');
        }

        if (normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        return $"xl/{normalized}";
    }

    private static (int Row, int Col) ParseCellReference(string reference)
    {
        var letters = new List<char>();
        var numbers = new List<char>();

        foreach (var character in reference)
        {
            if (char.IsLetter(character))
            {
                letters.Add(character);
            }
            else if (char.IsDigit(character))
            {
                numbers.Add(character);
            }
        }

        if (letters.Count == 0 || numbers.Count == 0)
        {
            return (0, 0);
        }

        var col = 0;
        foreach (var letter in letters)
        {
            col = (col * 26) + (char.ToUpperInvariant(letter) - 'A' + 1);
        }

        if (!int.TryParse(new string(numbers.ToArray()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var row))
        {
            return (0, 0);
        }

        return (row, col);
    }
}

public sealed class SheetData
{
    private readonly Dictionary<(int Row, int Col), CellData> _cells;

    public SheetData(Dictionary<(int Row, int Col), CellData> cells, int maxRow, int maxCol)
    {
        _cells = cells;
        MaxRow = maxRow;
        MaxCol = maxCol;
    }

    public int MaxRow { get; }
    public int MaxCol { get; }

    public string? GetText(int row, int col)
    {
        if (_cells.TryGetValue((row, col), out var cell))
        {
            return cell.Value;
        }

        return null;
    }

    public string? GetText(string reference)
    {
        var (row, col) = ParseCellReference(reference);
        return GetText(row, col);
    }

    public string? GetFormula(int row, int col)
    {
        if (_cells.TryGetValue((row, col), out var cell))
        {
            return cell.Formula;
        }

        return null;
    }

    public double? GetNumber(int row, int col) => NumberParser.TryParse(GetText(row, col));

    public double? GetNumber(string reference) => NumberParser.TryParse(GetText(reference));

    private static (int Row, int Col) ParseCellReference(string reference)
    {
        var letters = new List<char>();
        var numbers = new List<char>();

        foreach (var character in reference)
        {
            if (char.IsLetter(character))
            {
                letters.Add(character);
            }
            else if (char.IsDigit(character))
            {
                numbers.Add(character);
            }
        }

        if (letters.Count == 0 || numbers.Count == 0)
        {
            return (0, 0);
        }

        var col = 0;
        foreach (var letter in letters)
        {
            col = (col * 26) + (char.ToUpperInvariant(letter) - 'A' + 1);
        }

        if (!int.TryParse(new string(numbers.ToArray()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var row))
        {
            return (0, 0);
        }

        return (row, col);
    }
}

public sealed record CellData(string Value, string? Formula);
