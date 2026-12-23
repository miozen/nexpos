using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 全局数据表格行交互辅助（C-11）：
/// 统一实现“双击有效数据行进入编辑”与“右键数据行自动选中并弹出星云快捷菜单”。
/// </summary>
public static class DataGridRowInteractions
{
    public static void Attach(
        DataGrid grid,
        Action<object>? onDoubleClickRow,
        Func<object, ContextMenu?>? buildContextMenu = null)
    {
        if (onDoubleClickRow is not null)
        {
            grid.MouseDoubleClick += (_, e) =>
            {
                if (IsInsideInteractiveChild(e.OriginalSource as DependencyObject))
                {
                    return;
                }

                var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
                if (row?.Item is not null && row.Item != CollectionView.NewItemPlaceholder)
                {
                    grid.SelectedItem = row.Item;
                    onDoubleClickRow(row.Item);
                }
            };
        }

        if (buildContextMenu is not null)
        {
            grid.PreviewMouseRightButtonDown += (_, e) =>
            {
                var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
                if (row?.Item is not null && row.Item != CollectionView.NewItemPlaceholder)
                {
                    grid.SelectedItem = row.Item;
                    row.IsSelected = true;
                    grid.ContextMenu = buildContextMenu(row.Item);
                }
                else
                {
                    grid.ContextMenu = null;
                }
            };
        }
    }

    public static ContextMenu CreateMenu(params object[] items)
    {
        var menu = new ContextMenu();
        if (System.Windows.Application.Current?.TryFindResource("AppContextMenu") is Style menuStyle)
        {
            menu.Style = menuStyle;
        }

        foreach (var item in items)
        {
            if (item is not null)
            {
                menu.Items.Add(item);
            }
        }

        return menu;
    }

    public static MenuItem CreateItem(string header, Action onClick, bool isDanger = false, bool isEnabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = isEnabled
        };
        if (System.Windows.Application.Current?.TryFindResource("AppMenuItem") is Style itemStyle)
        {
            item.Style = itemStyle;
        }

        if (isDanger && System.Windows.Application.Current?.TryFindResource("DangerBrush") is Brush dangerBrush)
        {
            item.Foreground = dangerBrush;
        }

        item.Click += (_, _) => onClick();
        return item;
    }

    public static Separator CreateSeparator() => new()
    {
        Margin = new Thickness(6, 3, 6, 3),
        Background = System.Windows.Application.Current?.TryFindResource("BorderLightBrush") as Brush ?? Brushes.LightGray
    };

    private static bool IsInsideInteractiveChild(DependencyObject? source)
        => FindAncestor<ButtonBase>(source) is not null
           || FindAncestor<ScrollBar>(source) is not null
           || FindAncestor<DataGridColumnHeader>(source) is not null;

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
