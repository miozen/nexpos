using System;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.Desktop.Tests;

public sealed class P24MemberUiTests
{
    [Fact]
    public void MemberWindow_LoadsAllFourPagesWithoutXamlErrors()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wx_p24_ui_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Exception? failure = null;
        try
        {
            var storage = WanxiangStorageOptions.Resolve(
                explicitDataDir: Path.Combine(root, "data"), environmentName: "Testing");
            var services = new ServiceCollection();
            services.AddWanxiangInfrastructure(storage);
            using var provider = services.BuildServiceProvider();

            var thread = new Thread(() =>
            {
                try
                {
                    var application = System.Windows.Application.Current ?? new System.Windows.Application();
                    application.Resources["DefaultFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                    var window = new MemberManagementWindow(
                        provider.GetRequiredService<MemberManagementService>(),
                        provider.GetRequiredService<CurrentUserSession>());
                    window.ApplyTemplate();

                    var tabs = (TabControl)window.FindName("MemberTabs")!;
                    if (tabs.Items.Count != 4)
                    {
                        throw new Exception($"Expected 4 member pages, got {tabs.Items.Count}.");
                    }

                    var expectedHeaders = new[] { "会员档案", "资产流水", "沉睡与排行", "会员合并" };
                    for (var i = 0; i < expectedHeaders.Length; i++)
                    {
                        var header = ((TabItem)tabs.Items[i]!).Header as string;
                        if (header != expectedHeaders[i])
                        {
                            throw new Exception($"Unexpected tab header at {i}: '{header}'.");
                        }
                    }

                    foreach (var controlName in new[]
                             {
                                 "QuickSearchBox", "QuickCandidatePopup", "QuickCandidatesList",
                                 "AddButton", "EditButton", "DeleteButton", "TemplateButton",
                                 "ImportButton", "ExportButton", "MembersGrid", "LogsGrid", "DormantGrid",
                                 "RankGrid", "MergeSourceCombo", "MergeTargetCombo", "MergeRequestNoBox", "StatusText"
                             })
                    {
                        if (window.FindName(controlName) is null)
                        {
                            throw new Exception($"Missing control: {controlName}");
                        }
                    }

                    var popup = (Popup)window.FindName("QuickCandidatePopup")!;
                    if (popup.IsOpen)
                    {
                        throw new Exception("Quick candidate popup must start closed.");
                    }
                    if (!ReferenceEquals(popup.PlacementTarget, window.FindName("QuickSearchBox")))
                    {
                        throw new Exception("Quick candidate popup must be anchored to the search box.");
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
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MemberMenu_UsesMemberPermissionSnapshot()
    {
        var session = new CurrentUserSession();
        Assert.False(MenuPermissionPolicy.CanManageMembers(session));

        session.SignIn(new AuthenticatedUser(
            1, "viewer", "查看员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.MemberView], StringComparer.Ordinal)));
        Assert.True(MenuPermissionPolicy.CanManageMembers(session));
        Assert.False(MenuPermissionPolicy.CanManageMembers(new CurrentUserSession()));
    }

    [Fact]
    public void MemberQuickSearch_UsesLegacyDigitThreshold()
    {
        Assert.False(MemberQuickSearchPolicy.ShouldSearch(""));
        Assert.False(MemberQuickSearchPolicy.ShouldSearch("   "));
        Assert.False(MemberQuickSearchPolicy.ShouldSearch("123"));
        Assert.True(MemberQuickSearchPolicy.ShouldSearch("1234"));
        Assert.True(MemberQuickSearchPolicy.ShouldSearch("张"));
        Assert.True(MemberQuickSearchPolicy.ShouldSearch(" 张 "));
        Assert.True(MemberQuickSearchPolicy.IsPureDigits("8000"));
        Assert.False(MemberQuickSearchPolicy.IsPureDigits("张8000"));
    }

    [Fact]
    public void MemberQuickSearch_KeyboardNavigationStopsAtEdges()
    {
        Assert.Equal(-1, MemberQuickSearchPolicy.MoveIndex(-1, 1, 0));
        Assert.Equal(0, MemberQuickSearchPolicy.MoveIndex(-1, 1, 3));
        Assert.Equal(2, MemberQuickSearchPolicy.MoveIndex(-1, -1, 3));
        Assert.Equal(1, MemberQuickSearchPolicy.MoveIndex(0, 1, 3));
        Assert.Equal(2, MemberQuickSearchPolicy.MoveIndex(2, 1, 3));
        Assert.Equal(0, MemberQuickSearchPolicy.MoveIndex(0, -1, 3));
    }

    [Fact]
    public void MemberUi_KeepsLegacyConfirmTextAndWpfPhoneValidation()
    {
        Assert.Equal("仅无业务数据的误建档案可删除，确认继续？", MemberUiText.DeleteConfirm);
        Assert.Equal("请输入有效的 11 位手机号码。", MemberUiText.PhonePatternMessage);
        Assert.Equal("（不设置）", MemberUiText.NoLevelSelection);
    }

    [Fact]
    public void MemberXlsx_WritesLevelDropdown_AndReadsImportRowsBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wx_p24_xlsx_{Guid.NewGuid():N}.xlsx");
        try
        {
            var view = new MemberExportView(
                ["*会员姓名(必填)", "*手机号(必填11位)", "初始会员余额(本金)", "初始会员券(赠送)", "初始满减券(张数)", "[品牌特权] 测试品牌"],
                [new List<object> { "张三", "13800138000", "10.00", "2.00", "1", "银卡" }],
                "会员数据填写区",
                "智能会员导入模板.xlsx");

            MemberXlsx.Write(path, view, ["银卡", "金卡"]);

            using (var zip = ZipFile.OpenRead(path))
            {
                var sheet = zip.GetEntry("xl/worksheets/sheet1.xml");
                Assert.NotNull(sheet);
                using var reader = new StreamReader(sheet!.Open());
                var xml = reader.ReadToEnd();
                Assert.Contains("dataValidations", xml);
                Assert.Contains("银卡,金卡", xml);
            }

            var catalog = new MemberCatalogView(
                [new MemberBrandOptionView("42", "测试品牌")],
                [new MemberLevelOptionView("SILVER", "银卡", true)]);
            var rows = MemberXlsx.ReadImportRows(path, catalog);
            var row = Assert.Single(rows);
            Assert.Equal("张三", row.Name);
            Assert.Equal("13800138000", row.Phone);
            Assert.Equal(10m, row.Balance);
            Assert.Equal(2m, row.Coupon);
            Assert.Equal(1, row.VoucherCount);
            Assert.Equal("银卡", row.BrandLevels["42"]);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
