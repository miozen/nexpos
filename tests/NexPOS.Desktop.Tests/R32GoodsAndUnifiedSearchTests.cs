using System.Windows;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

/// <summary>
/// R3.2 商品资料域与 D-031 全局统一模糊搜索契约测试。
/// </summary>
[Collection("WpfSta")]
public sealed class R32GoodsAndUnifiedSearchTests
{
    [Fact]
    public void AdminWorkspaceStateStore_RetainsGoodsBrandAndComboUnifiedSearchStates()
    {
        var store = new AdminWorkspaceStateStore();
        var goodsState = new GoodsManagementPageState("绿叶", 1, 2, 1, 2, 50);
        var brandState = new BrandManagementPageState("LY_HG", 1, 50);
        var comboState = new ComboManagementPageState("礼盒", 1, 1, 50);

        store.Set(AdminMenuTreeBuilder.KeyGoodsList, goodsState);
        store.Set(AdminMenuTreeBuilder.KeyGoodsBrand, brandState);
        store.Set(AdminMenuTreeBuilder.KeyGoodsCombo, comboState);

        Assert.Equal(goodsState, store.Get<GoodsManagementPageState>(AdminMenuTreeBuilder.KeyGoodsList));
        Assert.Equal(brandState, store.Get<BrandManagementPageState>(AdminMenuTreeBuilder.KeyGoodsBrand));
        Assert.Equal(comboState, store.Get<ComboManagementPageState>(AdminMenuTreeBuilder.KeyGoodsCombo));
    }

    [Fact]
    public void UnifiedSearchBox_LoadsInStaAndSupportsPlaceholderAndText() => RunOnSta(() =>
    {
        var colors = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Colors.xaml", UriKind.Absolute)
        };
        var controls = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Controls.xaml", UriKind.Absolute)
        };

        var appResources = System.Windows.Application.Current!.Resources;
        appResources.MergedDictionaries.Add(colors);
        appResources.MergedDictionaries.Add(controls);

        var box = new UnifiedSearchBox { Placeholder = "统一模糊搜索..." };
        Assert.Equal("统一模糊搜索...", box.Placeholder);

        box.Text = "69012345";
        Assert.Equal("69012345", box.Text);

        box.Text = string.Empty;
        Assert.Equal(string.Empty, box.Text);
    });

    [Fact]
    public void AdminMenuTree_ShowsGoodsBrandComboOnlyWhenGoodsPermissionGranted()
    {
        var session = new CurrentUserSession();
        session.SignInAdmin(new AuthenticatedUser(
            5, "goods_ops", "商品管理员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.GoodsView], StringComparer.Ordinal)));

        var tree = AdminMenuTreeBuilder.Build(session);
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyGoodsList));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyGoodsBrand));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyGoodsCombo));
        Assert.Null(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeySysUsers));
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("STA UnifiedSearchBox 验证失败。", failure);
        }
    }
}
