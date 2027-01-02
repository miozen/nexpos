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
            int FindCol(string title, int fallback)
            {
                for (var i = 0; i < view.Headers.Count; i++)
                {
                    if (string.Equals(view.Headers[i], title, StringComparison.Ordinal)) return i;
                }
                return fallback;
            }

            if (view.BrandNames.Count > 0) validations[FindCol("品牌", 2)] = view.BrandNames;
            if (view.CategoryNames.Count > 0) validations[FindCol("分类", 3)] = view.CategoryNames;
            if (view.StatusNames.Count > 0) validations[FindCol("状态", 9)] = view.StatusNames;
            validations[FindCol("参与满减", 10)] = ["是", "否"];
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

        // 按表头名动态定位固定列（向下兼容不含「库存」列的旧版 Excel 模板）
        int ResolveCol(int fallback, params string[] names)
        {
            for (var i = 0; i < headers.Count; i++)
            {
                if (names.Any(n => string.Equals(headers[i], n, StringComparison.OrdinalIgnoreCase)))
                {
                    return i;
                }
            }
            return fallback;
        }

        var colBarcode = ResolveCol(0, "条码", "商品条码");
        var colName = ResolveCol(1, "商品名称", "名称");
        var colBrand = ResolveCol(2, "品牌");
        var colCategory = ResolveCol(3, "分类");
        var colUnit = ResolveCol(4, "单位");
        var colSize = ResolveCol(5, "规格");
        var colPurchase = ResolveCol(6, "进价");
        var colSale = ResolveCol(7, "零售价", "售价");
        var colStock = ResolveCol(-1, "库存", "当前库存");
        var colStatus = ResolveCol(colStock >= 0 ? 9 : 8, "状态");
        var colDiscount = ResolveCol(colStock >= 0 ? 10 : 9, "参与满减");
        var colDesc = ResolveCol(colStock >= 0 ? 11 : 10, "描述", "商品描述");

        var result = new List<GoodsImportRow>();
        foreach (var row in rows)
        {
            var barcode = Get(row, colBarcode);
            var name = Get(row, colName);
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

            var discText = Get(row, colDiscount);
            var isDiscount = !(discText.Equals("否", StringComparison.OrdinalIgnoreCase)
                || discText.Equals("false", StringComparison.OrdinalIgnoreCase)
                || discText == "0");

            decimal? stock = null;
            if (colStock >= 0)
            {
                var rawStock = Get(row, colStock);
                if (!string.IsNullOrWhiteSpace(rawStock))
                {
                    stock = ParseDecimal(rawStock);
                }
            }

            result.Add(new GoodsImportRow(
                barcode,
                name,
                NullIfEmpty(Get(row, colBrand)),
                NullIfEmpty(Get(row, colCategory)),
                NullIfEmpty(Get(row, colUnit)),
                NullIfEmpty(Get(row, colSize)),
                ParseDecimal(Get(row, colPurchase)),
                ParseDecimal(Get(row, colSale)),
                NullIfEmpty(Get(row, colStatus)),
                isDiscount,
                NullIfEmpty(Get(row, colDesc)),
                levelPrices,
                stock));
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
