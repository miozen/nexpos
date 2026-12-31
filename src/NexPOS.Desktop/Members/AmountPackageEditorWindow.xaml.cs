using System.Globalization;
using System.Windows;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class AmountPackageEditorWindow : Window
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly BrandAmountPackageDto? _existing;

    public AmountPackageEditorWindow(
        MemberAssetBenefitService assetService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        BrandAmountPackageDto? existing = null)
    {
        InitializeComponent();
        _assetService = assetService;
        _goodsService = goodsService;
        _session = session;
        _existing = existing;
        Title = existing is null ? "新增金额权益包" : "编辑金额权益包";

        Loaded += async (_, _) => await LoadBrandsAsync();
    }

    private async Task LoadBrandsAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var brands = (await _goodsService.GetCatalogAsync()).Brands;
                BrandCombo.ItemsSource = brands;

                if (_existing is not null)
                {
                    BrandCombo.SelectedItem = brands.FirstOrDefault(b => b.Id == _existing.BrandId);
                    NameBox.Text = _existing.Name;
                    FaceAmountBox.Text = _existing.FaceAmount.ToString("0.00", CultureInfo.InvariantCulture);
                    SalePriceBox.Text = _existing.SalePrice.ToString("0.00", CultureInfo.InvariantCulture);
                    SortBox.Text = _existing.SortOrder.ToString(CultureInfo.InvariantCulture);
                    EnabledCheck.IsChecked = _existing.Enabled;
                    RemarkBox.Text = _existing.Remark ?? string.Empty;
                }
                else if (brands.Count > 0)
                {
                    BrandCombo.SelectedIndex = 0;
                }
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载品牌列表失败：{ex.Message}";
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (BrandCombo.SelectedItem is not ProductBrandView brand)
        {
            ErrorText.Text = "请选择所属品牌。";
            return;
        }

        if (!decimal.TryParse(FaceAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var face) || face <= 0m)
        {
            ErrorText.Text = "请输入有效的可提货面额。";
            return;
        }

        if (!decimal.TryParse(SalePriceBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var sale) || sale < 0m)
        {
            ErrorText.Text = "请输入有效的实付售价。";
            return;
        }

        int.TryParse(SortBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort);

        SaveButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.SaveAmountPackageAsync(new SaveAmountPackageRequest(
                    _existing?.Id, brand.Id, NameBox.Text.Trim(), face, sale,
                    EnabledCheck.IsChecked == true, sort, RemarkBox.Text.Trim()));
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
