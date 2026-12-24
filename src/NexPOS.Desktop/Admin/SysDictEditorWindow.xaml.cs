using System.Windows;
using NexPOS.Application.System;

namespace NexPOS.Desktop.Admin;

public partial class SysDictEditorWindow : Window
{
    private readonly long? _editingId;

    public SysDictEditorWindow(SysDictView? existing)
    {
        InitializeComponent();
        _editingId = existing?.Id;
        if (existing is not null)
        {
            Title = "编辑系统字典";
            HeadingText.Text = $"编辑字典：{existing.DictName}";
            DictNameBox.Text = existing.DictName;
            DictDescBox.Text = existing.DictDesc ?? string.Empty;
        }
        Loaded += (_, _) => { DictNameBox.Focus(); DictNameBox.SelectAll(); };
    }

    public UpsertSysDictRequest Request { get; private set; } = null!;

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = DictNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            ErrorText.Text = "请输入字典名称。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        Request = new UpsertSysDictRequest(_editingId, name, DictDescBox.Text.Trim());
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
