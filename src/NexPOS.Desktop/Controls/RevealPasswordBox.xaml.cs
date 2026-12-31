using System.Windows;
using System.Windows.Controls;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 统一星云风格可显隐密码输入框（带“眼睛”切换明文/密文按钮，兼容 PasswordBox 的 Password/Focus/SelectAll/Clear 接口）。
/// </summary>
public partial class RevealPasswordBox : UserControl
{
    private bool _syncing;
    private bool _revealed;

    public RevealPasswordBox()
    {
        InitializeComponent();
        GotKeyboardFocus += (_, _) => FocusInner();
    }

    public string Password
    {
        get => _revealed ? InnerTextBox.Text : InnerPasswordBox.Password;
        set
        {
            var next = value ?? string.Empty;
            _syncing = true;
            InnerPasswordBox.Password = next;
            InnerTextBox.Text = next;
            _syncing = false;
        }
    }

    public void Clear() => Password = string.Empty;

    public void SelectAll()
    {
        if (_revealed)
        {
            InnerTextBox.SelectAll();
        }
        else
        {
            InnerPasswordBox.SelectAll();
        }
    }

    public new bool Focus() => FocusInner();

    private bool FocusInner() => _revealed ? InnerTextBox.Focus() : InnerPasswordBox.Focus();

    private void OnInnerPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        InnerTextBox.Text = InnerPasswordBox.Password;
        _syncing = false;
    }

    private void OnInnerTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        InnerPasswordBox.Password = InnerTextBox.Text;
        _syncing = false;
    }

    private void OnToggleRevealClick(object sender, RoutedEventArgs e)
    {
        _revealed = !_revealed;
        if (_revealed)
        {
            _syncing = true;
            InnerTextBox.Text = InnerPasswordBox.Password;
            _syncing = false;
            InnerPasswordBox.Visibility = Visibility.Collapsed;
            InnerTextBox.Visibility = Visibility.Visible;
            EyeButton.Content = "\uED1A"; // 闭眼图标
            InnerTextBox.Focus();
            InnerTextBox.CaretIndex = InnerTextBox.Text.Length;
        }
        else
        {
            _syncing = true;
            InnerPasswordBox.Password = InnerTextBox.Text;
            _syncing = false;
            InnerTextBox.Visibility = Visibility.Collapsed;
            InnerPasswordBox.Visibility = Visibility.Visible;
            EyeButton.Content = "\uE7B3"; // 眼睛图标
            InnerPasswordBox.Focus();
        }
    }
}
