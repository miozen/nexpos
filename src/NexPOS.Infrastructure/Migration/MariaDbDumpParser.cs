using System.Text;

namespace NexPOS.Infrastructure.LegacyImport;

/// <summary>
/// 方案 A：无 MariaDB 依赖的流式状态机 mysqldump 解析器。
/// - 自动从 CREATE TABLE 提取每表精确列序（兼容 V1.0.3 ~ V1.0.29 任意列差异）；
/// - 字符级状态机解析单行 / 多行 INSERT INTO ... VALUES (...),(...);，完整处理转义与内嵌逗号/括号/分号。
/// </summary>
public sealed class MariaDbDumpParser
{
    private readonly Dictionary<string, IReadOnlyList<string>> _tableColumns = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> TableColumns => _tableColumns;

    public void Parse(TextReader reader, Action<string, IReadOnlyList<string>, IReadOnlyList<string?>> onRow)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(onRow);

        string? currentCreateTable = null;
        List<string>? currentCreateCols = null;

        string? currentInsertTable = null;
        IReadOnlyList<string>? currentInsertCols = null;
        var insertBuffer = new StringBuilder();
        var inInsertValues = false;
        var inString = false;
        var escaped = false;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (inInsertValues)
            {
                if (insertBuffer.Length > 0)
                {
                    insertBuffer.Append('\n');
                }

                insertBuffer.Append(line);
                if (ScanForStatementTerminator(line, ref inString, ref escaped))
                {
                    EmitInsertValues(currentInsertTable!, currentInsertCols!, insertBuffer.ToString(), onRow);
                    insertBuffer.Clear();
                    inInsertValues = false;
                    currentInsertTable = null;
                    currentInsertCols = null;
                    inString = false;
                    escaped = false;
                }

                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                continue;
            }

            if (currentCreateTable is not null)
            {
                if (trimmed.StartsWith(")", StringComparison.Ordinal))
                {
                    _tableColumns[currentCreateTable] = currentCreateCols!;
                    currentCreateTable = null;
                    currentCreateCols = null;
                }
                else if (trimmed.StartsWith('`'))
                {
                    var endTick = trimmed.IndexOf('`', 1);
                    if (endTick > 1)
                    {
                        currentCreateCols!.Add(trimmed[1..endTick]);
                    }
                }

                continue;
            }

            if (trimmed.StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase))
            {
                var tableName = ExtractFirstBacktickIdentifier(trimmed, "CREATE TABLE ".Length, out var afterNameIdx);
                if (!string.IsNullOrEmpty(tableName))
                {
                    var openParen = trimmed.IndexOf('(', afterNameIdx);
                    var closeParen = trimmed.LastIndexOf(')');
                    if (openParen >= 0 && closeParen > openParen && trimmed.EndsWith(';'))
                    {
                        var inlineCols = new List<string>();
                        var inside = trimmed[(openParen + 1)..closeParen];
                        foreach (var part in inside.Split(','))
                        {
                            var colTrim = part.TrimStart();
                            if (colTrim.StartsWith('`'))
                            {
                                var endTick = colTrim.IndexOf('`', 1);
                                if (endTick > 1)
                                {
                                    inlineCols.Add(colTrim[1..endTick]);
                                }
                            }
                        }

                        _tableColumns[tableName] = inlineCols;
                    }
                    else
                    {
                        currentCreateTable = tableName;
                        currentCreateCols = [];
                    }
                }

                continue;
            }

            if (trimmed.StartsWith("INSERT INTO ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("INSERT IGNORE INTO ", StringComparison.OrdinalIgnoreCase))
            {
                var prefixLen = trimmed.StartsWith("INSERT IGNORE INTO ", StringComparison.OrdinalIgnoreCase)
                    ? "INSERT IGNORE INTO ".Length
                    : "INSERT INTO ".Length;

                var tableName = ExtractFirstBacktickIdentifier(trimmed, prefixLen, out var afterTableIdx);
                if (string.IsNullOrEmpty(tableName))
                {
                    continue;
                }

                var valuesIdx = IndexOfValuesKeyword(trimmed, afterTableIdx);
                if (valuesIdx < 0)
                {
                    continue;
                }

                IReadOnlyList<string>? explicitCols = ExtractExplicitInsertColumns(trimmed, afterTableIdx, valuesIdx);
                IReadOnlyList<string> cols = explicitCols
                    ?? (_tableColumns.TryGetValue(tableName, out var known) ? known : Array.Empty<string>());

                var valuesPart = trimmed[(valuesIdx + 6)..];
                inString = false;
                escaped = false;
                if (ScanForStatementTerminator(valuesPart, ref inString, ref escaped))
                {
                    EmitInsertValues(tableName, cols, valuesPart, onRow);
                }
                else
                {
                    currentInsertTable = tableName;
                    currentInsertCols = cols;
                    insertBuffer.Clear();
                    insertBuffer.Append(valuesPart);
                    inInsertValues = true;
                }
            }
        }
    }

    private static bool ScanForStatementTerminator(string text, ref bool inString, ref bool escaped)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        i++;
                    }
                    else
                    {
                        inString = false;
                    }
                }
            }
            else
            {
                if (ch == '\'')
                {
                    inString = true;
                }
                else if (ch == ';')
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void EmitInsertValues(
        string tableName,
        IReadOnlyList<string> cols,
        string valuesSection,
        Action<string, IReadOnlyList<string>, IReadOnlyList<string?>> onRow)
    {
        var i = 0;
        var len = valuesSection.Length;
        while (i < len)
        {
            while (i < len && valuesSection[i] != '(' && valuesSection[i] != ';')
            {
                i++;
            }

            if (i >= len || valuesSection[i] == ';')
            {
                break;
            }

            // Skip '('
            i++;
            var values = new List<string?>(cols.Count > 0 ? cols.Count : 16);
            while (i < len)
            {
                while (i < len && char.IsWhiteSpace(valuesSection[i]))
                {
                    i++;
                }

                if (i >= len)
                {
                    break;
                }

                if (valuesSection[i] == '\'')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < len)
                    {
                        var ch = valuesSection[i];
                        if (ch == '\\' && i + 1 < len)
                        {
                            i++;
                            sb.Append(UnescapeMySqlChar(valuesSection[i]));
                            i++;
                        }
                        else if (ch == '\'')
                        {
                            if (i + 1 < len && valuesSection[i + 1] == '\'')
                            {
                                sb.Append('\'');
                                i += 2;
                            }
                            else
                            {
                                i++;
                                break;
                            }
                        }
                        else
                        {
                            sb.Append(ch);
                            i++;
                        }
                    }

                    values.Add(sb.ToString());
                }
                else
                {
                    var start = i;
                    while (i < len && valuesSection[i] != ',' && valuesSection[i] != ')')
                    {
                        i++;
                    }

                    var raw = valuesSection[start..i].Trim();
                    if (string.Equals(raw, "NULL", StringComparison.OrdinalIgnoreCase))
                    {
                        values.Add(null);
                    }
                    else
                    {
                        values.Add(raw);
                    }
                }

                while (i < len && char.IsWhiteSpace(valuesSection[i]))
                {
                    i++;
                }

                if (i < len && valuesSection[i] == ',')
                {
                    i++;
                    continue;
                }

                if (i < len && valuesSection[i] == ')')
                {
                    i++;
                    break;
                }
            }

            onRow(tableName, cols, values);
        }
    }

    private static char UnescapeMySqlChar(char c) => c switch
    {
        '0' => '\0',
        'b' => '\b',
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        'Z' => '\x1A',
        '\'' => '\'',
        '"' => '"',
        '\\' => '\\',
        _ => c
    };

    private static string? ExtractFirstBacktickIdentifier(string text, int startIndex)
        => ExtractFirstBacktickIdentifier(text, startIndex, out _);

    private static string? ExtractFirstBacktickIdentifier(string text, int startIndex, out int afterIndex)
    {
        afterIndex = startIndex;
        var tick1 = text.IndexOf('`', startIndex);
        if (tick1 < 0)
        {
            return null;
        }

        var tick2 = text.IndexOf('`', tick1 + 1);
        if (tick2 < 0)
        {
            return null;
        }

        afterIndex = tick2 + 1;
        return text[(tick1 + 1)..tick2];
    }

    private static int IndexOfValuesKeyword(string text, int startIndex)
    {
        var idx = text.IndexOf("VALUES", startIndex, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            var beforeOk = idx == 0 || char.IsWhiteSpace(text[idx - 1]) || text[idx - 1] == ')' || text[idx - 1] == '`';
            var afterIdx = idx + 6;
            var afterOk = afterIdx == text.Length || char.IsWhiteSpace(text[afterIdx]) || text[afterIdx] == '(';
            if (beforeOk && afterOk)
            {
                return idx;
            }

            idx = text.IndexOf("VALUES", idx + 6, StringComparison.OrdinalIgnoreCase);
        }

        return -1;
    }

    private static IReadOnlyList<string>? ExtractExplicitInsertColumns(string text, int afterTableIdx, int valuesIdx)
    {
        var openParen = text.IndexOf('(', afterTableIdx);
        if (openParen < 0 || openParen >= valuesIdx)
        {
            return null;
        }

        var closeParen = text.LastIndexOf(')', valuesIdx);
        if (closeParen <= openParen)
        {
            return null;
        }

        var inside = text[(openParen + 1)..closeParen];
        var parts = inside.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cols = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            cols.Add(part.Trim('`', ' ', '"'));
        }

        return cols;
    }
}
