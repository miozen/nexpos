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

            DetailText.Text =
                $"会员：{member.Name}（{member.Code}）    手机：{member.Phone}    类型：{member.Type}\n" +
                $"余额：{member.Balance:N2}    会员券：{member.Coupon:N2}    未用满减券：{member.VoucherCount} 张\n" +
                $"累计消费：{member.ConsumeAmount:N2}    消费次数：{member.ConsumeTimes}    取消次数：{member.CancelTimes}\n" +
                $"品牌身份：{(member.BrandLevelDesc.Count == 0 ? "普通零售客" : string.Join("；", member.BrandLevelDesc.Select(x => $"{x.Key}: {x.Value}")))}\n" +
                $"最近到店：{(member.LastVisitTime?.ToString("yyyy-MM-dd HH:mm") ?? "—")}    备注：{member.Remark}";

            var topGoods = await _service.GetTop20GoodsAsync(_memberId);
            TopGoodsGrid.ItemsSource = topGoods.Select(MemberGoodsRankRow.From).ToList();

            var logs = await _service.QueryLogsAsync(new MemberLogQuery(_memberId, null, null, null, Size: 50));
            LogsGrid.ItemsSource = logs.Items.Select(MemberLogRow.From).ToList();
            StatusText.Text = $"资产权益聚合历史将在 P4 开放；当前展示原始流水 {logs.Total} 条（最多 50 条）。";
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

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
