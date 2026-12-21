using System.Windows;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop;

public partial class CustomerDisplayWindow : Window
{
    public bool IsManualPreview { get; }

    public CustomerDisplayWindow(PosDisplayState displayState, bool isManualPreview)
    {
        InitializeComponent();
        IsManualPreview = isManualPreview;
        DataContext = displayState;
    }
}
