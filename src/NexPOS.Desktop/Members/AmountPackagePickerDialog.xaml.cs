using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class AmountPackagePickerDialog : Window
{
    private sealed record Option(BrandAmountPackageDto Package)
    {
        public string DisplayText => $"{Package.BrandName} / {Package.Name} / 售价 ¥{Package.SalePrice:N2} / 权益 ¥{Package.FaceAmount:N2}";
    }

    public BrandAmountPackageDto? SelectedPackage => (PackageCombo.SelectedItem as Option)?.Package;

    public AmountPackagePickerDialog(IReadOnlyList<BrandAmountPackageDto> enabledPackages)
    {
        InitializeComponent();
        PackageCombo.ItemsSource = enabledPackages.Select(p => new Option(p)).ToList();
        if (enabledPackages.Count > 0)
        {
            PackageCombo.SelectedIndex = 0;
        }
        RefreshCard();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshCard();

    private void RefreshCard()
    {
        if (SelectedPackage is { } pkg)
        {
            DetailCard.Visibility = Visibility.Visible;
            BrandText.Text = pkg.BrandName;
            FaceAmountText.Text = $"¥{pkg.FaceAmount:N2}";
            SalePriceText.Text = $"¥{pkg.SalePrice:N2}";
            NextButton.IsEnabled = true;
        }
        else
        {
            DetailCard.Visibility = Visibility.Collapsed;
            NextButton.IsEnabled = false;
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (SelectedPackage is null) return;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
