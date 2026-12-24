using System.Windows;
using NexPOS.Application.System;

namespace NexPOS.Desktop.Admin;

public partial class SysDictDetailEditorWindow : Window
{
    private readonly long? _editingId;
    private readonly string _dictName;

    public SysDictDetailEditorWindow(string dictName, SysDictDetailView? existing)
    {
        InitializeComponent();
        _dictName = dictName;
        _editingId = existing?.Id;
        DictBox.Text = dictName;

        if (existing is not null)
        {
            Title = "编辑字典项";
            HeadingText.Text = $"编辑字典项：{existing.CnDesc}";
            ValueBox.Text = existing.Value;
            CnDescBox.Text = existing.CnDesc;
            SortBox.Text = existing.Sort.ToString();
            HiddenCheck.IsChecked = existing.Hidden;
        }
        Loaded += (_, _) => { ValueBox.Focus(); ValueBox.SelectAll(); };
    }

    public UpsertSysDictDetailRequest Request { get; private set; } = null!;

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var val = ValueBox.Text.Trim();
        var cn = CnDescBox.Text.Trim();
        if (string.IsNullOrEmpty(val) || string.IsNullOrEmpty(cn))
        {
            ErrorText.Text = "字典值与中文描述均不能为空。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (!int.TryParse(SortBox.Text.Trim(), out var sort) || sort < 0 || sort > 999)
        {
            ErrorText.Text = "排序必须为 0 到 999 之间的整数。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        Request = new UpsertSysDictDetailRequest(_editingId, _dictName, val, cn, null, sort, HiddenCheck.IsChecked == true);
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
