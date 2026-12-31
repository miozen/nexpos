using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using NexPOS.Application.Members;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Members;

/// <summary>
/// 会员导入模板/资产导出的最小 xlsx 读写器。无第三方依赖，列名与 sheet 名按旧版保留。
/// </summary>
public static class MemberXlsx
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Ns = MainNs;

    public static void Write(string path, MemberExportView view, IReadOnlyList<string>? levelNames = null)
    {
        var rows = view.Rows.Select(row => row.Select(ToStringInvariant).ToList()).ToList();
        var validations = new Dictionary<int, IReadOnlyList<string>>();
        if (levelNames is not null && levelNames.Count > 0)
        {
            const string prefix = "[品牌特权] ";
            for (var i = 0; i < view.Headers.Count; i++)
            {
                if (view.Headers[i].StartsWith(prefix, StringComparison.Ordinal))
                {
                    validations[i] = levelNames;
                }
            }
        }

        XlsxExport.Write(path, view.SheetName, view.Headers, rows, validations);
    }

    public static List<MemberImportRow> ReadImportRows(string path, MemberCatalogView catalog)
    {
        var brandNameToId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var b in catalog.Brands)
        {
            if (!string.IsNullOrWhiteSpace(b.Name))
            {
                brandNameToId[b.Name] = b.Id;
            }
        }

        // STAB-15: 允许文件在 Excel 中打开状态下正常导入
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
                return new List<MemberImportRow>();
            }

            var headerMap = ReadRow(rowElements[0], sharedStrings);
            var lastHeaderIndex = headerMap.Keys.DefaultIfEmpty(-1).Max();
            headers = Enumerable.Range(0, lastHeaderIndex + 1)
                .Select(index => headerMap.GetValueOrDefault(index, string.Empty))
                .ToList();
            foreach (var row in rowElements.Skip(1))
            {
                rows.Add(ReadRow(row, sharedStrings));
            }
        }

        var brandColumns = new Dictionary<int, string>();
        for (var i = 0; i < headers.Count; i++)
        {
            const string prefix = "[品牌特权] ";
            if (headers[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                brandColumns[i] = headers[i][prefix.Length..].Trim();
            }
        }

        var result = new List<MemberImportRow>();
        foreach (var row in rows)
        {
            var name = Get(row, 0);
            var phone = Get(row, 1);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(phone))
            {
                result.Add(new MemberImportRow(name, phone, 0m, 0m, 0, new Dictionary<string, string>(StringComparer.Ordinal)));
                continue;
            }

            var levels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in brandColumns)
            {
                var level = Get(row, pair.Key);
                if (!string.IsNullOrWhiteSpace(level))
                {
                    // 模板列头是品牌名，落库字段 brand 保存品牌 ID；查不到时保留原列名，避免静默丢数据。
                    var brandKey = brandNameToId.TryGetValue(pair.Value, out var brandId)
                        ? brandId
                        : pair.Value;
                    levels[brandKey] = level;
                }
            }

            result.Add(new MemberImportRow(
                name,
                phone,
                ParseDecimal(Get(row, 2)),
                ParseDecimal(Get(row, 3)),
                ParseInt(Get(row, 4)),
                levels));
        }
        return result;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
        {
            return new List<string>();
        }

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
                if (type == "s" && int.TryParse(raw, out var sharedIndex) && sharedIndex >= 0 && sharedIndex < sharedStrings.Count)
                {
                    value = sharedStrings[sharedIndex];
                }
                else
                {
                    value = raw;
                }
            }

            values[index] = value;
        }
        return values;
    }

    private static string Get(Dictionary<int, string> row, int index)
        => row.TryGetValue(index, out var value) ? value.Trim() : string.Empty;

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

    private static int ParseInt(string value)
    {
        var cleaned = (value ?? string.Empty).Trim().Replace(",", string.Empty);
        if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
            return result;
        if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec))
            return (int)Math.Truncate(dec);
        return 0;
    }

    private static string ToStringInvariant(object? value) => value switch
    {
        null => string.Empty,
        decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
