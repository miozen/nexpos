using System.IO;
using WanxiangPOS.Desktop.Pos;
using Xunit;

namespace WanxiangPOS.Desktop.Tests;

/// <summary>
/// P3 挂单本地持久化测试（D-027 #1）：验证 JSON 落盘、跨实例重载、按 Id 取回与损坏文件容错。
/// </summary>
public sealed class P3SuspendedCartStoreTests : IDisposable
{
    private readonly string _dataDir;

    public P3SuspendedCartStoreTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), $"wx_p3_suspend_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dataDir);
    }

    [Fact]
    public void Add_PersistsToJsonFile_AndGeneratesId()
    {
        var store = new SuspendedCartStore(_dataDir);
        var snapshot = new SuspendedCartSnapshot
        {
            Time = "10:30:00",
            MemberId = 123,
            Total = 88.5m,
            Cart = [new CartRow
            {
                GoodsId = 1, GoodsName = "矿泉水", Barcode = "6901",
                Quantity = 2m, MemberPrice = 3m
            }]
        };

        var saved = store.Add(snapshot);

        Assert.False(string.IsNullOrWhiteSpace(saved.Id));
        Assert.True(File.Exists(store.FilePath));
        Assert.Contains("suspended-carts.json", store.FilePath);
        var json = File.ReadAllText(store.FilePath);
        Assert.Contains("矿泉水", json);
        Assert.Contains(saved.Id, json);
    }

    [Fact]
    public void NewInstance_ReloadsSuspendedCarts_FromDisk()
    {
        var first = new SuspendedCartStore(_dataDir);
        first.Add(new SuspendedCartSnapshot
        {
            Time = "09:00:00", MemberId = 1, Total = 10m,
            Cart = [new CartRow { GoodsId = 1, GoodsName = "A", Barcode = "1", Quantity = 1m, MemberPrice = 10m }]
        });
        first.Add(new SuspendedCartSnapshot
        {
            Time = "11:00:00", MemberId = 2, Total = 20m,
            Cart = [new CartRow { GoodsId = 2, GoodsName = "B", Barcode = "2", Quantity = 2m, MemberPrice = 10m }]
        });

        // 模拟进程重启：全新实例从磁盘加载。
        var restarted = new SuspendedCartStore(_dataDir);
        var all = restarted.LoadAll();

        Assert.Equal(2, all.Count);
        Assert.Equal("09:00:00", all[0].Time); // 按时间升序
        Assert.Equal("11:00:00", all[1].Time);
        Assert.Equal(20m, all[1].Total);
        Assert.Equal("B", Assert.Single(all[1].Cart).GoodsName);
        Assert.Equal(2m, Assert.Single(all[1].Cart).Quantity);
    }

    [Fact]
    public void Take_RemovesById_AndPersistsRemoval()
    {
        var store = new SuspendedCartStore(_dataDir);
        var a = store.Add(new SuspendedCartSnapshot
        {
            Time = "10:00:00", MemberId = 0, Total = 5m, Cart = []
        });
        var b = store.Add(new SuspendedCartSnapshot
        {
            Time = "10:01:00", MemberId = 0, Total = 6m, Cart = []
        });

        var taken = store.Take(a.Id);

        Assert.NotNull(taken);
        Assert.Equal(a.Id, taken!.Id);
        Assert.Equal(5m, taken.Total);
        Assert.Single(store.LoadAll());
        Assert.Equal(b.Id, store.LoadAll()[0].Id);

        // 重启后仍只剩一条
        var restarted = new SuspendedCartStore(_dataDir);
        Assert.Single(restarted.LoadAll());
        Assert.Null(restarted.Take(a.Id)); // 重复取回返回 null
    }

    [Fact]
    public void CorruptedJsonFile_TreatedAsEmpty_WithoutThrowing()
    {
        File.WriteAllText(Path.Combine(_dataDir, "suspended-carts.json"), "{ this is not json");

        var store = new SuspendedCartStore(_dataDir);

        Assert.Empty(store.LoadAll());
        // 下一笔挂单能覆盖重建
        store.Add(new SuspendedCartSnapshot { Time = "12:00:00", MemberId = 0, Total = 1m, Cart = [] });
        Assert.Single(new SuspendedCartStore(_dataDir).LoadAll());
    }

    [Fact]
    public void Clear_RemovesAllAndPersists()
    {
        var store = new SuspendedCartStore(_dataDir);
        store.Add(new SuspendedCartSnapshot { Time = "10:00:00", MemberId = 0, Total = 1m, Cart = [] });
        store.Add(new SuspendedCartSnapshot { Time = "10:01:00", MemberId = 0, Total = 2m, Cart = [] });

        store.Clear();

        Assert.Empty(store.LoadAll());
        Assert.Empty(new SuspendedCartStore(_dataDir).LoadAll());
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataDir))
        {
            try { Directory.Delete(_dataDir, recursive: true); } catch { }
        }
    }
}
