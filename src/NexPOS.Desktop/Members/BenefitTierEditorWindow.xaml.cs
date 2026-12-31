using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class BenefitTierEditorWindow : Window
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly BrandBenefitTierDto? _existing;
    private bool _ready;

    public BenefitTierEditorWindow(
        MemberAssetBenefitService assetService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        BrandBenefitTierDto? existing = null)
    {
        InitializeComponent();
        _assetService = assetService;
        _goodsService = goodsService;
        _session = session;
        _existing = existing;
        Title = existing is null ? "新增权益档位" : "编辑权益档位";

        _ready = true;
        Loaded += async (_, _) => await LoadLookupsAsync();
    }

    private async Task LoadLookupsAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var brands = (await _goodsService.GetCatalogAsync()).Brands;
                var levels = await _goodsService.ListMemberLevelsAsync();

                BrandCombo.ItemsSource = brands;
                LevelCombo.ItemsSource = levels;

                if (_existing is not null)
                {
                    BrandCombo.SelectedItem = brands.FirstOrDefault(b => b.Id == _existing.BrandId);
                    TypeCombo.SelectedIndex = _existing.BenefitType == BrandBenefitTier.TypeTarget ? 1 : 0;
                    NameBox.Text = _existing.Name;
                    QtyBox.Text = _existing.TargetQuantity.ToString("0.##", CultureInfo.InvariantCulture);
                    TargetAmountBox.Text = _existing.TargetAmount.ToString("0.00", CultureInfo.InvariantCulture);
                    SalePriceBox.Text = _existing.SalePrice.ToString("0.00", CultureInfo.InvariantCulture);
                    LevelCombo.SelectedItem = levels.FirstOrDefault(l => string.Equals(l.LevelCode, _existing.UpgradeLevelCode, StringComparison.OrdinalIgnoreCase));
                    SortBox.Text = _existing.SortOrder.ToString(CultureInfo.InvariantCulture);
                    EnabledCheck.IsChecked = _existing.Enabled;
                    RemarkBox.Text = _existing.Remark ?? string.Empty;
                }
                else if (brands.Count > 0)
                {
                    BrandCombo.SelectedIndex = 0;
                    if (levels.Count > 0) LevelCombo.SelectedIndex = 0;
                }
            }

            UpdateFieldState();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载基础资料失败：{ex.Message}";
        }
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        UpdateFieldState();
    }

    private void UpdateFieldState()
    {
        var isTarget = ((TypeCombo.SelectedItem as ComboBoxItem)?.Tag as string) == BrandBenefitTier.TypeTarget;
        QtyBox.IsEnabled = !isTarget;
        TargetAmountBox.IsEnabled = isTarget;
        LevelCombo.IsEnabled = isTarget;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (BrandCombo.SelectedItem is not ProductBrandView brand)
        {
            ErrorText.Text = "请选择所属品牌。";
            return;
        }

        var type = (TypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? BrandBenefitTier.TypeQuantity;
        decimal.TryParse(QtyBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var qty);
        decimal.TryParse(TargetAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var targetAmt);
        decimal.TryParse(SalePriceBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var salePrice);
        int.TryParse(SortBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort);
        var levelCode = (LevelCombo.SelectedItem as MemberLevelView)?.LevelCode;

        SaveButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.SaveBenefitTierAsync(new SaveBenefitTierRequest(
                    _existing?.Id,
                    brand.Id,
                    type,
                    NameBox.Text.Trim(),
                    type == BrandBenefitTier.TypeQuantity ? qty : 0m,
                    type == BrandBenefitTier.TypeTarget ? targetAmt : 0m,
                    salePrice,
                    type == BrandBenefitTier.TypeTarget ? levelCode : null,
                    EnabledCheck.IsChecked == true,
                    sort,
                    RemarkBox.Text.Trim()));
            }

            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"保存失败：{ex.Message}";
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }
}
