using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NexPOS.Application.System;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop;

public partial class CustomerDisplayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    private readonly PosDisplayState _displayState;
    private readonly CustomerDisplayConfigService? _configService;
    private readonly DispatcherTimer _carouselTimer;
    private readonly List<string> _playlist = [];
    private readonly List<QrRenderItem> _defaultQrs = [];
    private bool _configEnabled = true;
    private string _welcomeText = "欢迎光临，谢谢惠购！";
    private int _currentSlideIndex;

    public bool IsManualPreview { get; }

    public CustomerDisplayWindow(
        PosDisplayState displayState,
        bool isManualPreview,
        CustomerDisplayConfigService? configService = null)
    {
        InitializeComponent();
        _displayState = displayState;
        _configService = configService;
        IsManualPreview = isManualPreview;
        ShowInTaskbar = isManualPreview;
        DataContext = displayState;

        _carouselTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _carouselTimer.Tick += OnCarouselTick;

        _displayState.PropertyChanged += OnDisplayStateChanged;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;
        SizeChanged += (_, _) => StartMarqueeAnimation();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!IsManualPreview)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
            }
        }
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await ReloadConfigAsync();
        RenderState();
        StartMarqueeAnimation();
        _carouselTimer.Start();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _carouselTimer.Stop();
        _carouselTimer.Tick -= OnCarouselTick;
        MarqueeText.BeginAnimation(Canvas.LeftProperty, null);
        _displayState.PropertyChanged -= OnDisplayStateChanged;
    }

    private async void OnDisplayStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PosDisplayState.SchedulerTickCount) or nameof(PosDisplayState.LastHeartbeatText))
        {
            return;
        }

        if (e.PropertyName == nameof(PosDisplayState.CartScrollRatio))
        {
            var ratio = _displayState.CartScrollRatio;
            if (ratio is >= 0.0 and <= 1.0)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && SplitLivePanel.Visibility == Visibility.Visible && CartScrollViewer.ScrollableHeight > 0.5)
                    {
                        CartScrollViewer.ScrollToVerticalOffset(CartScrollViewer.ScrollableHeight * ratio);
                    }
                });
            }
            return;
        }

        if (e.PropertyName == nameof(PosDisplayState.ConfigVersion))
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                await ReloadConfigAsync();
                RenderState();
            });
            return;
        }

        await Dispatcher.InvokeAsync(RenderState);
    }

    private async Task ReloadConfigAsync()
    {
        if (_configService is null)
        {
            return;
        }

        try
        {
            var view = await _configService.GetAsync();
            _configEnabled = view.Enabled;
            _welcomeText = string.IsNullOrWhiteSpace(view.WelcomeText) ? "欢迎光临，谢谢惠购！" : view.WelcomeText.Trim();
            var sec = Math.Clamp(view.IntervalSeconds, 3, 60);
            _carouselTimer.Interval = TimeSpan.FromSeconds(sec);

            _playlist.Clear();
            if (view.Playlist is not null)
            {
                _playlist.AddRange(view.Playlist);
            }

            _defaultQrs.Clear();
            if (view.PaymentQrCodes is not null)
            {
                foreach (var qr in view.PaymentQrCodes.Where(x => x.IsDefault))
                {
                    var bmp = LoadBitmap(qr.ImagePath);
                    if (bmp is not null)
                    {
                        _defaultQrs.Add(new QrRenderItem(qr.Name, bmp));
                    }
                }
            }
        }
        catch
        {
            // 副屏配置读取异常时保留上次有效缓存，不阻塞收银
        }
    }

    private void OnCarouselTick(object? sender, EventArgs e)
    {
        if (_playlist.Count <= 1 || !_configEnabled) return;
        if (!string.Equals(_displayState.DisplayMode, "STANDBY", StringComparison.OrdinalIgnoreCase)) return;

        _currentSlideIndex = (_currentSlideIndex + 1) % _playlist.Count;
        RenderStandbyPoster();
    }

    private void RenderState()
    {
        if (!IsLoaded) return;

        if (!_configEnabled)
        {
            SleepPanel.Visibility = Visibility.Visible;
            IdlePanel.Visibility = Visibility.Collapsed;
            SplitLivePanel.Visibility = Visibility.Collapsed;
            SuccessPanel.Visibility = Visibility.Collapsed;
            return;
        }

        SleepPanel.Visibility = Visibility.Collapsed;

        var mode = _displayState.DisplayMode ?? "STANDBY";
        if (string.Equals(mode, "SUCCESS", StringComparison.OrdinalIgnoreCase))
        {
            IdlePanel.Visibility = Visibility.Collapsed;
            SplitLivePanel.Visibility = Visibility.Collapsed;
            SuccessPanel.Visibility = Visibility.Visible;
            SuccessAmountText.Text = $"实收 ¥{_displayState.SuccessAmount:N2}";
            return;
        }

        if (string.Equals(mode, "CASHIER", StringComparison.OrdinalIgnoreCase))
        {
            IdlePanel.Visibility = Visibility.Collapsed;
            SuccessPanel.Visibility = Visibility.Collapsed;
            SplitLivePanel.Visibility = Visibility.Visible;

            var lineViews = _displayState.CartLines.Select(x => new CartLineView(x)).ToList();
            LiveCartTitleText.Text = $"清单 ({lineViews.Count})";
            LiveCartLinesList.ItemsSource = lineViews;
            var activeIdx = _displayState.ActiveLineIndex;
            var count = lineViews.Count;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (count == 0) return;
                if (activeIdx < 0 || activeIdx >= count - 1)
                {
                    CartScrollViewer.ScrollToEnd();
                }
                else
                {
                    var ratio = (double)activeIdx / Math.Max(1, count - 1);
                    CartScrollViewer.ScrollToVerticalOffset(CartScrollViewer.ScrollableHeight * ratio);
                }
            }), DispatcherPriority.Loaded);

            if (!string.IsNullOrWhiteSpace(_displayState.MaskedMemberName))
            {
                LiveMemberBadge.Visibility = Visibility.Visible;
                LiveMemberBadgeText.Text = _displayState.MaskedMemberName;
            }
            else
            {
                LiveMemberBadge.Visibility = Visibility.Collapsed;
            }

            var amount = _displayState.PaymentPromptAmount > 0m
                ? _displayState.PaymentPromptAmount
                : _displayState.CartLines.Sum(x => x.SubTotal);
            LiveRightAmountText.Text = $"¥{amount:N2}";

            if (!string.IsNullOrWhiteSpace(_displayState.PromoThresholdText))
            {
                LivePromoText.Text = _displayState.PromoThresholdText;
                LivePromoText.Visibility = Visibility.Visible;
            }
            else
            {
                LivePromoText.Visibility = Visibility.Collapsed;
            }

            var isPayMode = !string.IsNullOrWhiteSpace(_displayState.PaymentPromptText);
            if (isPayMode)
            {
                LiveRightTitleText.Text = "请支付";
                LivePayQrSection.Visibility = _defaultQrs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                PayQrList.ItemsSource = _defaultQrs.ToList();
            }
            else
            {
                LiveRightTitleText.Text = "订单总计";
                LivePayQrSection.Visibility = Visibility.Collapsed;
            }
            return;
        }

        // STANDBY
        SuccessPanel.Visibility = Visibility.Collapsed;
        SplitLivePanel.Visibility = Visibility.Collapsed;
        IdlePanel.Visibility = Visibility.Visible;
        FallbackTitleText.Text = string.IsNullOrWhiteSpace(_displayState.StoreName) ? "NexPOS 智慧门店" : _displayState.StoreName;
        if (!string.Equals(MarqueeText.Text, _welcomeText, StringComparison.Ordinal))
        {
            MarqueeText.Text = _welcomeText;
            StartMarqueeAnimation();
        }
        RenderStandbyPoster();
    }

    private void RenderStandbyPoster()
    {
        if (_playlist.Count > 0)
        {
            _currentSlideIndex %= _playlist.Count;
            var bmp = LoadBitmap(_playlist[_currentSlideIndex]);
            PosterImage.Source = bmp;
            PosterImage.Visibility = bmp is not null ? Visibility.Visible : Visibility.Collapsed;
            PosterFallback.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            PosterImage.Source = null;
            PosterImage.Visibility = Visibility.Collapsed;
            PosterFallback.Visibility = Visibility.Visible;
        }
    }

    private BitmapImage? LoadBitmap(string? relPath)
    {
        if (_configService is null || string.IsNullOrWhiteSpace(relPath)) return null;
        try
        {
            var full = _configService.ResolveAssetFullPath(relPath);
            if (!File.Exists(full)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = 1920;
            bmp.UriSource = new Uri(full, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void StartMarqueeAnimation()
    {
        if (!IsLoaded) return;
        MarqueeText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textWidth = Math.Max(200, MarqueeText.DesiredSize.Width);
        var trackWidth = ActualWidth > 100 ? ActualWidth : 1366;
        var durationSec = Math.Max(8, (trackWidth + textWidth) / 85.0);
        var anim = new DoubleAnimation
        {
            From = trackWidth,
            To = -textWidth,
            Duration = TimeSpan.FromSeconds(durationSec),
            RepeatBehavior = RepeatBehavior.Forever
        };
        MarqueeText.BeginAnimation(Canvas.LeftProperty, anim);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private sealed record QrRenderItem(string Name, BitmapImage Thumbnail);

    private sealed class CartLineView(DisplayCartLineItem item)
    {
        public string Name => item.Name;
        public string QtyText => $"x {item.Quantity:0.###}";
        public string OriginalPriceText => $"¥{item.OriginalPrice:N2}";
        public string ActualPriceText => $"¥{item.ActualPrice:N2}";
        public string SubTotalText => $"¥{item.SubTotal:N2}";
        public Visibility StrikethroughVisibility => item.OriginalPrice > item.ActualPrice ? Visibility.Visible : Visibility.Collapsed;
    }
}
