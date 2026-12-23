using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 全局输入交互附加行为（C-13）：
/// 键盘 Tab 切入或鼠标首次点击聚焦 TextBox 时自动全选文本，提升连续录入价格、库存、规格等数值的效率。
/// </summary>
public static class InputBehaviors
{
    public static readonly DependencyProperty SelectAllOnFocusProperty = DependencyProperty.RegisterAttached(
        "SelectAllOnFocus",
        typeof(bool),
        typeof(InputBehaviors),
        new PropertyMetadata(false, OnSelectAllOnFocusChanged));

    public static bool GetSelectAllOnFocus(DependencyObject obj) => (bool)obj.GetValue(SelectAllOnFocusProperty);

    public static void SetSelectAllOnFocus(DependencyObject obj, bool value) => obj.SetValue(SelectAllOnFocusProperty, value);

    private static void OnSelectAllOnFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox textBox)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            textBox.GotKeyboardFocus += OnGotKeyboardFocus;
            textBox.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }
        else
        {
            textBox.GotKeyboardFocus -= OnGotKeyboardFocus;
            textBox.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        }
    }

    private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { IsReadOnly: false } textBox)
        {
            textBox.SelectAll();
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBox { IsReadOnly: false, IsKeyboardFocusWithin: false } textBox)
        {
            e.Handled = true;
            textBox.Focus();
        }
    }
}
