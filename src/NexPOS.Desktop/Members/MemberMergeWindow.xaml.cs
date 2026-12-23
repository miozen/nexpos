using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

/// <summary>
/// R3.3 会员合并星云模态窗口（C-12）：
/// 复用 MemberManagementService.MergePreviewAsync / MergeAsync，先预检再幂等执行。
/// </summary>
public partial class MemberMergeWindow : Window
{
    private readonly MemberManagementService _memberService;
    private readonly CurrentUserSession _session;
    private readonly MemberView _source;
    private bool _previewAllowed;

    public MemberMergeWindow(
        MemberManagementService memberService,
        CurrentUserSession session,
        MemberView source,
        IReadOnlyList<MemberView> candidates)
    {
        InitializeComponent();
        _memberService = memberService;
        _session = session;
        _source = source;

        TitleText.Text = $"合并会员：{source.Name}";
        SourceSummaryText.Text = $"{source.Name}（{source.Phone}）· 余额 {source.Balance:N2} · 会员券 {source.Coupon:N2}";

        var targets = candidates
            .Where(x => x.Id != source.Id && !x.Deleted)
            .Select(x => new TargetOption(x.Id, $"{x.Name}（{x.Phone}）· 余额 {x.Balance:N2}"))
            .ToList();
        TargetCombo.ItemsSource = targets;
        if (targets.Count > 0)
        {
            TargetCombo.SelectedIndex = 0;
        }
    }

    public bool Merged { get; private set; }

    private TargetOption? SelectedTarget => TargetCombo.SelectedItem as TargetOption;

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        _previewAllowed = false;
        ConfirmButton.IsEnabled = false;
        ErrorText.Text = string.Empty;
    }

    private async void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (SelectedTarget is null)
        {
            ErrorText.Text = "请选择目标会员。";
            return;
        }

        PreviewButton.IsEnabled = false;
        ConfirmButton.IsEnabled = false;
        ErrorText.Text = string.Empty;
        try
        {
            MemberMergePreviewView preview;
            using (_session.BeginAdminScope())
            {
                preview = await _memberService.MergePreviewAsync(_source.Id, SelectedTarget.Id);
            }

            var lines = new List<string>
            {
                $"源会员：{preview.Source.Name}（{preview.Source.Phone}）余额 {preview.Source.Balance:N2} / 券 {preview.Source.Coupon:N2}",
                $"目标会员：{preview.Target.Name}（{preview.Target.Phone}）余额 {preview.Target.Balance:N2} / 券 {preview.Target.Coupon:N2}",
                $"源会员历史订单：{preview.SourceOrderCount} 笔，未使用满减券：{preview.SourceUnusedCouponCount} 张"
            };
            if (preview.Blockers.Count > 0)
            {
                lines.Add("阻塞项：" + string.Join("；", preview.Blockers));
            }
            else
            {
                lines.Add("预检通过：满足合并条件，点击“确认合并”后将归并资产并软删除源会员。");
            }

            PreviewText.Text = string.Join(Environment.NewLine, lines);
            _previewAllowed = preview.MergeAllowed;
            ConfirmButton.IsEnabled = _previewAllowed;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"预检失败：{ex.Message}";
        }
        finally
        {
            PreviewButton.IsEnabled = true;
        }
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (!_previewAllowed || SelectedTarget is null)
        {
            ErrorText.Text = "请先完成合并预检。";
            return;
        }

        var reason = ReasonBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            ErrorText.Text = "请填写合并原因。";
            return;
        }

        if (MessageBox.Show(
                $"确认将源会员「{_source.Name}」合并到目标会员「{SelectedTarget.DisplayLabel}」吗？此操作不可撤销。",
                "确认会员合并",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        ConfirmButton.IsEnabled = false;
        ErrorText.Text = string.Empty;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _memberService.MergeAsync(new MemberMergeCommand(
                    $"MERGE-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..32],
                    _source.Id,
                    SelectedTarget.Id,
                    reason));
            }

            Merged = true;
            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
            ConfirmButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"合并失败：{ex.Message}";
            ConfirmButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private sealed record TargetOption(long Id, string DisplayLabel);
}
