using System.Windows;

namespace WanxiangPOS.Desktop.Pos;

public partial class RetrieveSuspendedDialog : Window
{
    public int SelectedIndex { get; private set; } = -1;

    public RetrieveSuspendedDialog(IReadOnlyList<SuspendedCartSnapshot> suspended)
    {
        InitializeComponent();
        SuspendList.ItemsSource = suspended
            .Select(s => $"{s.Time}  会员ID:{s.MemberId}  应收 ¥{s.Total:N2}\n{s.GoodsSummary}")
            .ToList();
        if (suspended.Count > 0)
        {
            SuspendList.SelectedIndex = 0;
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
            MessageBox.Show("请先选择一条挂单。", "取回挂单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SelectedIndex = SuspendList.SelectedIndex;
        DialogResult = true;
        Close();
    }
}
