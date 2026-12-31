using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Desktop.Goods;
using NexPOS.Desktop.Inventory;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.Desktop.Tests;

[Collection("WpfSta")]
public sealed class P23InventoryUiTests
{
    // D-025：以下为当前界面文案稳定性快照，不再要求与旧版 Vue 逐字一致。
    [Fact]
    public void LegacyConfirmTexts_ArePreservedVerbatim()
    {
        Assert.Equal("您有商品的本次进价为 0 元，确定要继续入库吗？", InventoryUiText.InboundZeroPrice);
        Assert.Equal("继续入库", InventoryUiText.InboundZeroConfirm);
        Assert.Equal("我回去改改", InventoryUiText.InboundZeroCancel);
        Assert.Equal("盘点后，系统的库存将被强制替换为【货架实际数量】，此操作不可逆，确定执行吗？", InventoryUiText.CheckConfirm);
        Assert.Equal("确定覆盖", InventoryUiText.CheckConfirmOk);
        Assert.Equal("再核对一下", InventoryUiText.CheckConfirmCancel);
        Assert.Equal("请务必填写报损原因（如：过期），方便日后查账", InventoryUiText.OutboundReasonRequired);
        Assert.Equal("确认报损", InventoryUiText.OutboundConfirmOk);
    }

    // D-025：导出 Sheet 名/列名按旧版保留；界面标题仅作当前文案稳定性校验。
    [Fact]
    public void LegacyFootnoteAndExportNames_ArePreserved()
    {
        Assert.Equal("* 成本快照记录了变动发生时的移动加权平均单价（入库除外，记录为录入价）。", InventoryUiText.StockLogFootnote);
        Assert.Equal("进销存财报与盈亏审计", InventoryUiText.AnalysisTitle);
        Assert.Equal("周转预警中心 (Lead Time)", InventoryUiText.TurnoverTitle);
        Assert.Equal("采购入库单", InventoryUiText.AuditTitle("INBOUND"));
        Assert.Equal("报损单", InventoryUiText.AuditTitle("OUTBOUND"));
    }

    [Fact]
    public void ManualAdjustIsExplicitlyMarkedAsAuthorizedChange()
    {
        Assert.Contains("MANUAL", InventoryUiText.ManualAdjustTitle);
        Assert.Contains("D-024", InventoryUiText.ManualAdjustHint);
    }

    [Fact]
    public void InventoryWindow_LoadsAllSevenPagesWithoutXamlErrors()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wx_p23_ui_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Exception? failure = null;
        try
        {
            var storage = WanxiangStorageOptions.Resolve(
                explicitDataDir: Path.Combine(root, "data"), environmentName: "Testing");
            var services = new ServiceCollection();
            services.AddWanxiangInfrastructure(storage);
            using var provider = services.BuildServiceProvider();
#pragma warning disable xUnit1031 // 该用例必须在 STA 线程构造 WPF 资源，不能改成异步测试主线程
            provider.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync().GetAwaiter().GetResult();
            provider.GetRequiredService<AuthenticationService>()
                .LoginAsync("admin", SystemBootstrapService.InitialAdminPassword).GetAwaiter().GetResult();
#pragma warning restore xUnit1031

            var thread = new Thread(() =>
            {
                try
                {
                    var application = System.Windows.Application.Current ?? new System.Windows.Application();
                    application.Resources["DefaultFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                    EnsureNebulaResourcesMerged(application);
                    var window = new InventoryManagementWindow(
                        provider.GetRequiredService<InventoryManagementService>(),
                        provider.GetRequiredService<CurrentUserSession>());
                    window.ApplyTemplate();
                    var tabs = (TabControl)window.FindName("InventoryTabs")!;
                    if (tabs.Items.Count != 7)
                    {
                        throw new Exception($"Expected 7 inventory pages, got {tabs.Items.Count}.");
                    }

                    // D-025：界面按当前 WPF 统一风格，页签使用纯文本标题，不再保留旧版 emoji/图标前缀。
                    var expectedHeaders = new[]
                    {
                        "入库", "盘点", "报损", "库存流水", "进销存财报", "周转预警", "手工改库存"
                    };
                    for (var i = 0; i < expectedHeaders.Length; i++)
                    {
                        var header = ((TabItem)tabs.Items[i]!).Header as string;
                        if (header != expectedHeaders[i])
                        {
                            throw new Exception($"Unexpected tab header at {i}: '{header}'.");
                        }
                    }

                    window.Close();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void XlsxExport_WritesSheetNameAndRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wx_p23_export_{Guid.NewGuid():N}.xlsx");
        try
        {
            XlsxExport.Write(path, "进销存明细", ["商品", "数量"],
                [new[] { "测试商品", "3" }]);
            using var zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
            var workbook = zip.GetEntry("xl/workbook.xml");
            Assert.NotNull(workbook);
            using var reader = new StreamReader(workbook!.Open());
            Assert.Contains("进销存明细", reader.ReadToEnd());
            var sheet = zip.GetEntry("xl/worksheets/sheet1.xml");
            Assert.NotNull(sheet);
            using var sheetReader = new StreamReader(sheet!.Open());
            Assert.Contains("测试商品", sheetReader.ReadToEnd());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void InventoryMenu_UsesGoodsPermissionSnapshot()
    {
        var session = new CurrentUserSession();
        Assert.False(MenuPermissionPolicy.CanManageInventory(session));

        session.SignIn(new AuthenticatedUser(
            1, "viewer", "查看员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.GoodsView], StringComparer.Ordinal)));
        Assert.True(MenuPermissionPolicy.CanManageInventory(session));
        Assert.False(MenuPermissionPolicy.CanManageInventory(new CurrentUserSession()));
    }

    [Fact]
    public void Def002_GoodsXlsx_WriteAndReadImportRows_RoundTripsDynamicMatrixColumns()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wx_goods_xlsx_{Guid.NewGuid():N}.xlsx");
        try
        {
            var exportView = new GoodsExportView(
                "商品资料导出",
                ["条码", "商品名称", "品牌", "分类", "单位", "规格", "进价", "零售价", "状态", "参与满减", "描述", "[金卡会员] 会员价", "[金卡会员] 用券额"],
                [
                    ["690123456", "绿叶洗手液", "绿叶", "日化", "瓶", "500ml", 12.50m, 29.90m, "在售", "是", "测试描述", 24.00m, 5.00m],
                    ["690654321", "普通纸巾", "清风", "纸品", "包", "100抽", 3.00m, 6.00m, "下架", "否", "", 5.50m, ""]
                ],
                ["绿叶", "清风"],
                ["日化", "纸品"],
                ["在售", "售罄", "下架"]);

            GoodsXlsx.Write(path, exportView, includeDropdowns: true);
            var imported = GoodsXlsx.ReadImportRows(path);

            Assert.Equal(2, imported.Count);
            Assert.Equal("690123456", imported[0].Barcode);
            Assert.Equal("绿叶洗手液", imported[0].Name);
            Assert.Equal("绿叶", imported[0].BrandName);
            Assert.Equal("日化", imported[0].CategoryName);
            Assert.Equal(12.50m, imported[0].PurchasePrice);
            Assert.Equal(29.90m, imported[0].SalePrice);
            Assert.True(imported[0].IsDiscountParticipable);
            Assert.True(imported[0].LevelPrices.TryGetValue("金卡会员", out var lp0));
            Assert.Equal(24.00m, lp0.MemberPrice);
            Assert.Equal(5.00m, lp0.MemberCoupon);

            Assert.Equal("690654321", imported[1].Barcode);
            Assert.False(imported[1].IsDiscountParticipable);
            Assert.True(imported[1].LevelPrices.TryGetValue("金卡会员", out var lp1));
            Assert.Equal(5.50m, lp1.MemberPrice);
            Assert.Equal(0m, lp1.MemberCoupon);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void EnsureNebulaResourcesMerged(System.Windows.Application app)
    {
        if (app.Resources.MergedDictionaries.Any(d =>
                d.Source is not null && d.Source.OriginalString.Contains("Themes/Controls.xaml", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Colors.xaml", UriKind.Absolute)
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Controls.xaml", UriKind.Absolute)
        });
    }
}
