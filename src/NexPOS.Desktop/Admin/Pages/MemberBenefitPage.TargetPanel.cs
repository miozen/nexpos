using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>MemberBenefitPage 分部实现：会员升级计划（TARGET）建立与取消面板。</summary>
public partial class MemberBenefitPage
{
    // ==================== P1-6: 会员升级计划（1:1 对齐 TargetBenefitPanel.vue） ====================

    private async void OnAddTargetClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit) return;
        _isSubmitting = true;
        AddTargetButton.IsEnabled = false;
        try
        {
            List<BrandBenefitTierDto> tiers;
            using (BeginScope())
            {
                tiers = (await _assetService.ListBenefitTiersAsync(benefitType: BrandBenefitTier.TypeTarget))
                    .Where(t => t.Enabled)
                    .ToList();
            }

            if (tiers.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "暂无启用的升级目标档位，请先在后台「品牌权益档位」中配置 TARGET 档位。");
                return;
            }

            var dlg = new TargetPlanCreateDialog(tiers) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || dlg.SelectedTier is not { } tier) return;

            using (BeginScope())
            {
                await _assetService.CreateTargetPlanAsync(new CreateTargetPlanRequest(
                    _selectedMember.Id, tier.BrandId, tier.Id, tier.Name,
                    tier.TargetAmount, tier.UpgradeLevelCode!, dlg.Reason, null,
                    InitialProgress: dlg.InitialProgress));
            }

            FeedbackBar.Show(FeedbackLevel.Success, "升级计划已建立。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"建立升级计划失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            AddTargetButton.IsEnabled = CanEdit;
        }
    }

    private async void OnTargetCancelClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || !CanEdit || sender is not FrameworkElement { DataContext: TargetPlanRow row }) return;
        var dlg = new TargetPlanCancelDialog($"{row.BrandName} · {row.PlanName}（当前 ¥{row.CurrentAmount:N2} / 目标 ¥{row.TargetAmount:N2}）")
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() != true) return;

        _isSubmitting = true;
        try
        {
            using (BeginScope())
            {
                await _assetService.CancelTargetPlanAsync(row.Source.Id, dlg.CancelReason);
            }
            FeedbackBar.Show(FeedbackLevel.Success, "升级计划已取消。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"取消升级计划失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
        }
    }

}