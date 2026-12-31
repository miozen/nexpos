using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using NexPOS.Application.Goods;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Goods;

/// <summary>
/// DEF-002: 商品 Excel 模板下载、矩阵批量导入与全量导出的原生零依赖 xlsx 读写器。
/// </summary>
public static class GoodsXlsx
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Ns = MainNs;

    public static void Write(string path, GoodsExportView view, bool includeDropdowns = true)
    {
        var rows = view.Rows.Select(row => row.Select(ToStringInvariant).ToList()).ToList();
        var validations = new Dictionary<int, IReadOnlyList<string>>();
        if (includeDropdowns)
        {
            if (view.BrandNames.Count > 0) validations[2] = view.BrandNames;
            if (view.CategoryNames.Count > 0) validations[3] = view.CategoryNames;
            if (view.StatusNames.Count > 0) validations[8] = view.StatusNames;
            validations[9] = ["是", "否"];
        }

        XlsxExport.Write(path, view.SheetName, view.Headers, rows, validations);
    }

    public static List<GoodsImportRow> ReadImportRows(string path)
    {
        // STAB-15: 使用 FileShare.ReadWrite，允许文件在 Excel 中保持打开状态下正常导入
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        var sharedStrings = ReadSharedStrings(zip);
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? throw new InvalidDataException("导入文件缺少工作表。");

        List<string> headers;
        var rows = new List<Dictionary<int, string>>();
        using (var reader = new StreamReader(sheet.Open()))
        {
            var doc = XDocument.Load(reader);
            var rowElements = doc.Descendants(Ns + "row").OrderBy(r => (int?)r.Attribute("r") ?? 0).ToList();
            if (rowElements.Count == 0)
            {
                return [];
            }

            var headerMap = ReadRow(rowElements[0], sharedStrings);
            var lastHeaderIndex = headerMap.Keys.DefaultIfEmpty(-1).Max();
            headers = Enumerable.Range(0, lastHeaderIndex + 1)
                .Select(index => headerMap.GetValueOrDefault(index, string.Empty).Trim())
                .ToList();
            foreach (var row in rowElements.Skip(1))
            {
                rows.Add(ReadRow(row, sharedStrings));
            }
        }

        // 解析动态会员价/用券额列：支持 "[等级名] 会员价" / "[等级名] 用券额"
        var priceCols = new Dictionary<int, string>();
        var couponCols = new Dictionary<int, string>();
        for (var i = 0; i < headers.Count; i++)
        {
            var h = headers[i];
            if (h.StartsWith('[') && h.EndsWith("] 会员价", StringComparison.Ordinal))
            {
                var key = h[1..^"] 会员价".Length].Trim();
                if (!string.IsNullOrEmpty(key)) priceCols[i] = key;
            }
            else if (h.StartsWith('[') && h.EndsWith("] 用券额", StringComparison.Ordinal))
            {
                var key = h[1..^"] 用券额".Length].Trim();
                if (!string.IsNullOrEmpty(key)) couponCols[i] = key;
            }
        }

        var result = new List<GoodsImportRow>();
        foreach (var row in rows)
        {
            var barcode = Get(row, 0);
            var name = Get(row, 1);
            if (string.IsNullOrWhiteSpace(barcode) && string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var levelPrices = new Dictionary<string, (decimal MemberPrice, decimal MemberCoupon)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (colIdx, levelKey) in priceCols)
            {
                var raw = Get(row, colIdx);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var price = ParseDecimal(raw);
                levelPrices[levelKey] = (price, levelPrices.TryGetValue(levelKey, out var cur) ? cur.MemberCoupon : 0m);
            }

            foreach (var (colIdx, levelKey) in couponCols)
            {
                var raw = Get(row, colIdx);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var coupon = ParseDecimal(raw);
                levelPrices[levelKey] = (levelPrices.TryGetValue(levelKey, out var cur) ? cur.MemberPrice : 0m, coupon);
            }

            var discText = Get(row, 9);
            var isDiscount = !(discText.Equals("否", StringComparison.OrdinalIgnoreCase)
                || discText.Equals("false", StringComparison.OrdinalIgnoreCase)
                || discText == "0");

            result.Add(new GoodsImportRow(
                barcode,
                name,
                NullIfEmpty(Get(row, 2)),
                NullIfEmpty(Get(row, 3)),
                NullIfEmpty(Get(row, 4)),
                NullIfEmpty(Get(row, 5)),
                ParseDecimal(Get(row, 6)),
                ParseDecimal(Get(row, 7)),
                NullIfEmpty(Get(row, 8)),
                isDiscount,
                NullIfEmpty(Get(row, 10)),
                levelPrices));
        }

        return result;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return [];

        using var reader = new StreamReader(entry.Open());
        var doc = XDocument.Load(reader);
        return doc.Descendants(Ns + "si")
            .Select(si => string.Concat(si.Descendants(Ns + "t").Select(t => t.Value)))
            .ToList();
    }

    private static Dictionary<int, string> ReadRow(XElement row, IReadOnlyList<string> sharedStrings)
    {
        var values = new Dictionary<int, string>();
        foreach (var cell in row.Elements(Ns + "c"))
        {
            var index = ColumnIndex((string?)cell.Attribute("r") ?? string.Empty);
            var type = (string?)cell.Attribute("t") ?? string.Empty;
            string value;

            if (type == "inlineStr")
            {
                value = string.Concat(cell.Descendants(Ns + "t").Select(t => t.Value));
            }
            else
            {
                var raw = cell.Element(Ns + "v")?.Value ?? string.Empty;
                value = type == "s" && int.TryParse(raw, out var sharedIndex) && sharedIndex >= 0 && sharedIndex < sharedStrings.Count
                    ? sharedStrings[sharedIndex]
                    : raw;
            }

            values[index] = value;
        }
        return values;
    }

    private static string Get(Dictionary<int, string> row, int index)
        => row.TryGetValue(index, out var value) ? value.Trim() : string.Empty;

    private static string? NullIfEmpty(string value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsLetter))
        {
            index = index * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        }
        return Math.Max(0, index - 1);
    }

    private static decimal ParseDecimal(string value)
    {
        var cleaned = (value ?? string.Empty).Trim().TrimStart('¥', '￥', '$').TrimEnd('元').Replace(",", string.Empty).Trim();
        return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var result) ? result : 0m;
    }

    private static string ToStringInvariant(object? value) => value switch
    {
        null => string.Empty,
        decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
