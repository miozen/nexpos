using System.Windows;
using NexPOS.Application.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class MemberProfileWindow : Window
{
    private readonly MemberManagementService _service;
    private readonly long _memberId;

    public MemberProfileWindow(MemberManagementService service, long memberId)
    {
        InitializeComponent();
        _service = service;
        _memberId = memberId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var member = await _service.GetDetailAsync(_memberId);
            if (member is null)
            {
                StatusText.Text = "会员不存在或已被删除。";
                return;
            }

            var remarkPart = string.IsNullOrWhiteSpace(member.Remark) ? string.Empty : $"    备注：{member.Remark}";
            DetailText.Text =
                $"会员：{member.Name}    手机：{member.Phone}    类型：{FormatMemberType(member.Type)}\n" +
                $"余额：{member.Balance:N2}    会员券：{member.Coupon:N2}    满减券：{member.VoucherCount} 张\n" +
                $"累计消费：{member.ConsumeAmount:N2}    消费次数：{member.ConsumeTimes}    取消次数：{member.CancelTimes}\n" +
                $"品牌身份：{(member.BrandLevelDesc.Count == 0 ? "普通零售客" : string.Join("；", member.BrandLevelDesc.Select(x => $"{x.Key}: {x.Value}")))}\n" +
                $"最近到店：{(member.LastVisitTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "从未到店")}{remarkPart}";

            var topGoods = await _service.GetTop20GoodsAsync(_memberId);
            TopGoodsGrid.ItemsSource = topGoods.Select(MemberGoodsRankRow.From).ToList();

            var logs = await _service.QueryLogsAsync(new MemberLogQuery(_memberId, null, null, null, Size: 50));
            LogsGrid.ItemsSource = logs.Items.Select(MemberLogRow.From).ToList();
            StatusText.Text = $"当前展示最近 {logs.Total} 条资产流水（最多显示 50 条；复杂权益聚合将在 R3.6 接入）。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"画像加载失败：{ex.Message}";
        }
    }

    private static string FormatMemberType(string? type) => (type ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "MEMBER" => "普通会员",
        "VIP" => "VIP 会员",
        "INNER" => "内部会员",
        "" => "普通会员",
        _ => type!.Trim()
    };

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
