using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WanxiangPOS.Desktop.Pos;

/// <summary>
/// 挂单本地持久化存储（D-027 #1）：替代旧版浏览器 localStorage，落到本地数据目录的 suspended-carts.json。
/// 进程内收银台持有同一 Singleton 实例；挂单/取回时立即原子写盘，重启后挂单不丢失。
/// </summary>
public sealed class SuspendedCartStore
{
    private const string FileName = "suspended-carts.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // 商品名等中文原样落盘，便于人工核对
    };

    private readonly string _filePath;
    private readonly object _sync = new();
    private List<SuspendedCartSnapshot> _cache;

    public SuspendedCartStore(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new ArgumentException("数据目录不能为空。", nameof(dataDirectory));
        }

        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, FileName);
        _cache = LoadFromFile();
    }

    public string FilePath => _filePath;

    /// <summary>读取全部挂单（按挂单时间字符串升序，与旧版 localStorage 顺序一致）。</summary>
    public IReadOnlyList<SuspendedCartSnapshot> LoadAll()
    {
        lock (_sync)
        {
            return _cache.OrderBy(x => x.Time, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>新增挂单；Id 为空时生成 Guid，写盘后返回快照。</summary>
    public SuspendedCartSnapshot Add(SuspendedCartSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var item = new SuspendedCartSnapshot
        {
            Id = string.IsNullOrWhiteSpace(snapshot.Id) ? Guid.NewGuid().ToString("N") : snapshot.Id,
            Time = snapshot.Time,
            MemberId = snapshot.MemberId,
            MemberName = snapshot.MemberName,
            MemberPhone = snapshot.MemberPhone,
            MemberLevelDesc = snapshot.MemberLevelDesc,
            MemberBalance = snapshot.MemberBalance,
            MemberCoupon = snapshot.MemberCoupon,
            MemberVoucherCount = snapshot.MemberVoucherCount,
            Total = snapshot.Total,
            Cart = [.. snapshot.Cart]
        };

        lock (_sync)
        {
            // 同 Id 覆盖（异常恢复场景），否则追加。
            _cache.RemoveAll(x => x.Id == item.Id);
            _cache.Add(item);
            Persist();
        }
        return item;
    }

    /// <summary>按 Id 取回并移除挂单；不存在返回 null。</summary>
    public SuspendedCartSnapshot? Take(string id)
    {
        lock (_sync)
        {
            var index = _cache.FindIndex(x => x.Id == id);
            if (index < 0)
            {
                return null;
            }

            var item = _cache[index];
            _cache.RemoveAt(index);
            Persist();
            return item;
        }
    }

    /// <summary>清空全部挂单。</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _cache.Clear();
            Persist();
        }
    }

    private List<SuspendedCartSnapshot> LoadFromFile()
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            // 反序列化失败视为空（损坏文件不阻断收银，下一笔挂单会覆盖重建）。
            return JsonSerializer.Deserialize<List<SuspendedCartSnapshot>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Persist()
    {
        // 先写临时文件再原子替换，避免进程中断时留下半截 JSON。
        var tempPath = _filePath + ".tmp";
        var json = JsonSerializer.Serialize(_cache, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
