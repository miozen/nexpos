using System.IO;
using System.IO.Compression;
using System.Text;

namespace NexPOS.Desktop.Inventory;

/// <summary>
/// 无第三方依赖的最小 xlsx 写出器：保留旧版 sheet 名、列名与数据，供进销存/周转报表导出。
/// </summary>
public static class XlsxExport
{
    public static void Write(string path, string sheetName, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
        => Write(path, sheetName, headers, rows, listValidations: null);

    /// <summary>
    /// 写出 XLSX，并可为指定列附加中文下拉选项。key 为从 0 开始的列索引。
    /// </summary>
    public static void Write(
        string path,
        string sheetName,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? listValidations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var safeSheet = SanitizeSheetName(sheetName);

        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
            "</Types>");
        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        WriteEntry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>");
        WriteEntry(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            $"<sheets><sheet name=\"{Escape(safeSheet)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        WriteEntry(zip, "xl/styles.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"1\"><fill><patternFill patternType=\"none\"/></fill></fills>" +
            "<borders count=\"1\"><border/></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/></cellXfs>" +
            "</styleSheet>");

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        sb.Append(BuildRow(1, headers));
        for (var i = 0; i < rows.Count; i++)
        {
            sb.Append(BuildRow(i + 2, rows[i]));
        }
        sb.Append("</sheetData>");
        sb.Append(BuildDataValidations(listValidations));
        sb.Append("</worksheet>");
        WriteEntry(zip, "xl/worksheets/sheet1.xml", sb.ToString());
    }

    private static string BuildDataValidations(IReadOnlyDictionary<int, IReadOnlyList<string>>? validations)
    {
        if (validations is null || validations.Count == 0)
        {
            return string.Empty;
        }

        var columns = validations
            .Select(pair => new
            {
                pair.Key,
                Values = pair.Value.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Escape).ToList()
            })
            .Where(x => x.Values.Count > 0)
            .ToList();

        var sb = new StringBuilder();
        sb.Append($"<dataValidations count=\"{columns.Count}\">");
        foreach (var pair in columns)
        {
            var values = pair.Values;
            var column = ColumnName(pair.Key);
            sb.Append("<dataValidation type=\"list\" allowBlank=\"1\" showErrorMessage=\"1\" " +
                      "errorTitle=\"会员等级\" error=\"请从列表中选择会员等级\" " +
                      $"sqref=\"{column}2:{column}1001\">");
            sb.Append($"<formula1>&quot;{string.Join(',', values)}&quot;</formula1>");
            sb.Append("</dataValidation>");
        }
        sb.Append("</dataValidations>");
        return sb.ToString();
    }

    private static string BuildRow(int rowIndex, IReadOnlyList<string> cells)
    {
        var sb = new StringBuilder($"<row r=\"{rowIndex}\">");
        for (var i = 0; i < cells.Count; i++)
        {
            var reference = $"{ColumnName(i)}{rowIndex}";
            sb.Append($"<c r=\"{reference}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(cells[i] ?? string.Empty)}</t></is></c>");
        }
        sb.Append("</row>");
        return sb.ToString();
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        var value = index + 1;
        while (value > 0)
        {
            var remainder = (value - 1) % 26;
            name = (char)('A' + remainder) + name;
            value = (value - 1) / 26;
        }
        return name;
    }

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string Escape(string value)
        => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&apos;");

    private static string SanitizeSheetName(string name)
    {
        var invalid = new[] { '\\', '/', '?', '*', '[', ']', ':' };
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return cleaned.Length <= 31 ? cleaned : cleaned[..31];
    }
}
