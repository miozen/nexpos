using System.Windows;
using System.Windows.Input;

namespace NexPOS.Desktop.Pos;

public partial class RetrieveSuspendedDialog : Window
{
    private sealed class SuspendItemVm(SuspendedCartSnapshot s)
    {
        public string HeaderText => $"{s.Time}   ·   {(string.IsNullOrWhiteSpace(s.MemberName) ? "普通散客" : s.MemberName)}（{s.Cart.Sum(x => x.Quantity):0.###} 件）";
        public string TotalText => $"¥{s.Total:N2}";
        public string GoodsSummary => s.GoodsSummary;
    }

    public int SelectedIndex { get; private set; } = -1;

    public RetrieveSuspendedDialog(IReadOnlyList<SuspendedCartSnapshot> suspended)
    {
        InitializeComponent();
        SuspendList.ItemsSource = suspended.Select(s => new SuspendItemVm(s)).ToList();
        if (suspended.Count > 0)
        {
            SuspendList.SelectedIndex = 0;
        }
        Loaded += (_, _) => SuspendList.Focus();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnCancel(this, new RoutedEventArgs());
        }
        else if (e.Key == Key.Enter && SuspendList.SelectedIndex >= 0)
        {
            e.Handled = true;
            OnRetrieve(this, new RoutedEventArgs());
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SuspendList.SelectedIndex >= 0)
        {
            OnRetrieve(this, new RoutedEventArgs());
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        SelectedIndex = -1;
        DialogResult = false;
        Close();
    }

    private void OnRetrieve(object sender, RoutedEventArgs e)
    {
        if (SuspendList.SelectedIndex < 0)
        {
            return;
        }

        SelectedIndex = SuspendList.SelectedIndex;
        DialogResult = true;
        Close();
    }
}
