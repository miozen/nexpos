using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 1:1 复刻旧版客显副屏配置（总控启停、轮播间隔、公告标语、门店海报素材库、待机轮播排期、收款码资产映射 + 前台 POS 实时状态机直连与自动轮播）。
/// </summary>
public partial class CustomerDisplayConfigPage : UserControl, IAdminPage
{
    private readonly CustomerDisplayConfigService _service;
    private readonly CurrentUserSession _session;
    private readonly PosDisplayState? _displayState;
    private readonly DispatcherTimer _carouselTimer;
    private readonly List<string> _library = [];
    private readonly List<string> _playlist = [];
    private readonly ObservableCollection<QrCardItem> _qrItems = [];
    private readonly Dictionary<string, BitmapImage?> _bitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private string _paymentCodesCompat = "CASH,BALANCE,AGGREGATE";
    private string _previewMode = "auto";
    private int _currentSlideIndex;
    private string? _savedSnapshot;
    private bool _loading;
    private bool _isSaving;
    private bool _marqueeRunning;

    public CustomerDisplayConfigPage(
        CustomerDisplayConfigService service,
        CurrentUserSession session,
        PosDisplayState? displayState = null)
    {
        InitializeComponent();
        _service = service;
        _session = session;
        _displayState = displayState;
        PaymentQrList.ItemsSource = _qrItems;

        _carouselTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _carouselTimer.Tick += OnCarouselTick;

        if (_displayState is not null)
        {
            _displayState.PropertyChanged += OnPosDisplayStateChanged;
        }
        else
        {
            SyncStatusText.Text = "离线预览模式";
        }

        Loaded += async (_, _) =>
        {
            await LoadAsync();
            StartMarqueeAnimation();
            _carouselTimer.Start();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysCustomerDisplay;
    public bool HasUnsavedChanges => !_loading && _savedSnapshot is not null && !string.Equals(CaptureFormSnapshot(), _savedSnapshot, StringComparison.Ordinal);
    public string UnsavedChangesMessage => "客显副屏配置有未保存修改，确定离开吗？";
    public void SaveState(AdminWorkspaceStateStore store) { }

    public void DisposePage()
    {
        _carouselTimer.Stop();
        _carouselTimer.Tick -= OnCarouselTick;
        _marqueeRunning = false;
        PreviewWelcomeText.BeginAnimation(Canvas.LeftProperty, null);
        if (_displayState is not null)
        {
            _displayState.PropertyChanged -= OnPosDisplayStateChanged;
        }
    }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            CustomerDisplayConfigView view;
            using (_session.BeginAdminScope())
            {
                view = await _service.GetAsync();
            }

            EnabledCheck.IsChecked = view.Enabled;
            IntervalBox.Text = view.IntervalSeconds.ToString();
            WelcomeTextBox.Text = view.WelcomeText;
            PromoThresholdBox.Text = view.PromoThreshold;
            PromoTemplateBox.Text = view.PromoTemplate;
            _paymentCodesCompat = view.PaymentCodes;

            _library.Clear();
            if (view.Library is not null) _library.AddRange(view.Library);

            _playlist.Clear();
            if (view.Playlist is not null) _playlist.AddRange(view.Playlist);

            // 在后台线程预解码全部缩略图与首张预览图，避免进入页面时阻塞 UI 线程导致卡顿
            var allPaths = _library
                .Concat(_playlist)
                .Concat(view.PaymentQrCodes?.Select(x => x.ImagePath) ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var firstSlide = _playlist.FirstOrDefault();

            var preloaded = await Task.Run(() =>
            {
                var map = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in allPaths)
                {
                    map[$"{p}|240"] = DecodeBitmap(p, 240);
                }
                if (!string.IsNullOrWhiteSpace(firstSlide))
                {
                    map[$"{firstSlide}|640"] = DecodeBitmap(firstSlide, 640);
                }
                return map;
            });

            foreach (var kv in preloaded)
            {
                _bitmapCache[kv.Key] = kv.Value;
            }

            _qrItems.Clear();
            if (view.PaymentQrCodes is not null)
            {
                foreach (var qr in view.PaymentQrCodes)
                {
                    _qrItems.Add(new QrCardItem
                    {
                        Name = qr.Name,
                        ImagePath = qr.ImagePath,
                        IsDefault = qr.IsDefault,
                        Thumbnail = LoadBitmap(qr.ImagePath, 240)
                    });
                }
            }

            RefreshPosterLists();
            UpdateEnabledUi();
            UpdatePreview();
            _savedSnapshot = CaptureFormSnapshot();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载客显配置失败：{ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        if (!int.TryParse(IntervalBox.Text.Trim(), out var interval) || interval is < 3 or > 60)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "海报轮播间隔必须为 3 到 60 之间的整数秒。");
            return;
        }

        _isSaving = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var qrDtos = _qrItems
                .Where(x => !string.IsNullOrWhiteSpace(x.Name) || !string.IsNullOrWhiteSpace(x.ImagePath))
                .Select(x => new DisplayPaymentQrItem(x.Name.Trim(), x.ImagePath, x.IsDefault))
                .ToList();

            using (_session.BeginAdminScope())
            {
                await _service.UpdateAsync(new UpdateCustomerDisplayConfigRequest(
                    WelcomeTextBox.Text.Trim(),
                    PromoThresholdBox.Text.Trim(),
                    PromoTemplateBox.Text.Trim(),
                    _paymentCodesCompat,
                    EnabledCheck.IsChecked == true,
                    interval,
                    _library.ToList(),
                    _playlist.ToList(),
                    qrDtos));
            }

            _savedSnapshot = CaptureFormSnapshot();
            _displayState?.NotifyConfigChanged();
            FeedbackBar.Show(FeedbackLevel.Success, "客显播控与结算收款码配置已保存生效。");
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存客显配置失败：{ex.Message}");
        }
        finally
        {
            _isSaving = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private void OnUploadPosterClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择门店待机海报图片（支持 PNG/JPG/WEBP，≤10MB）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string relPath;
            using (_session.BeginAdminScope())
            {
                relPath = _service.ImportDisplayImage(dlg.FileName, "posters");
            }

            _library.Insert(0, relPath);
            RefreshPosterLists();
            UpdatePreview();
            FeedbackBar.Show(FeedbackLevel.Success, "海报素材已上传至隔离资产库，点击「加入轮播」即可排期。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"上传海报失败：{ex.Message}");
        }
    }

    private void OnAddToPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LibraryCardItem item }) return;
        if (!_playlist.Contains(item.RelativePath))
        {
            _playlist.Add(item.RelativePath);
            RefreshPosterLists();
            UpdatePreview();
        }
    }

    private void OnRemoveFromPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PlaylistCardItem item }) return;
        _playlist.Remove(item.RelativePath);
        RefreshPosterLists();
        UpdatePreview();
    }

    private void OnDeleteLibraryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LibraryCardItem item }) return;
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除海报素材",
                "确定从门店海报素材库中删除该图片吗？（若正在待机轮播排期中将同步移出）",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        _library.Remove(item.RelativePath);
        _playlist.Remove(item.RelativePath);
        RefreshPosterLists();
        UpdatePreview();
    }

    private void OnAddPaymentQrClick(object sender, RoutedEventArgs e)
    {
        _qrItems.Add(new QrCardItem { Name = $"收款通道{_qrItems.Count + 1}", IsDefault = _qrItems.Count == 0 });
        UpdatePreview();
    }

    private void OnUploadQrImageClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: QrCardItem card }) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择聚合收款码图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string relPath;
            using (_session.BeginAdminScope())
            {
                relPath = _service.ImportDisplayImage(dlg.FileName, "qrcodes");
            }

            card.ImagePath = relPath;
            card.Thumbnail = LoadBitmap(relPath, 240);
            UpdatePreview();
            FeedbackBar.Show(FeedbackLevel.Success, "收款码图片已上传。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"上传收款码失败：{ex.Message}");
        }
    }

    private void OnDeletePaymentQrClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QrCardItem card })
        {
            _qrItems.Remove(card);
            UpdatePreview();
        }
    }

    private void RefreshPosterLists()
    {
        PlaylistCountText.Text = $"共 {_playlist.Count} 张";
        PlaylistEmptyText.Visibility = _playlist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistItems.ItemsSource = _playlist.Select((p, idx) => new PlaylistCardItem(idx + 1, p, LoadBitmap(p, 240))).ToList();

        LibraryEmptyText.Visibility = _library.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryItems.ItemsSource = _library.Select(p =>
        {
            var inPlay = _playlist.Contains(p);
            return new LibraryCardItem(p, LoadBitmap(p, 240), inPlay ? "已在排期" : "加入轮播", !inPlay);
        }).ToList();
    }

    private BitmapImage? LoadBitmap(string? relPath, int decodePixelWidth = 640)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var cacheKey = $"{relPath}|{decodePixelWidth}";
        if (_bitmapCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var bmp = DecodeBitmap(relPath, decodePixelWidth);
        _bitmapCache[cacheKey] = bmp;
        return bmp;
    }

    private BitmapImage? DecodeBitmap(string? relPath, int decodePixelWidth)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        try
        {
            var full = _service.ResolveAssetFullPath(relPath);
            if (!File.Exists(full)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            if (decodePixelWidth > 0)
            {
                bmp.DecodePixelWidth = decodePixelWidth;
            }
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

    private void UpdateEnabledUi()
    {
        var enabled = EnabledCheck.IsChecked == true;
        EnabledCheck.Content = enabled ? "已启动" : "已停用";
        ConfigBodyPanel.IsEnabled = enabled;
        ConfigBodyPanel.Opacity = enabled ? 1.0 : 0.45;
    }

    private void OnCarouselTick(object? sender, EventArgs e)
    {
        if (_playlist.Count <= 1) return;
        _currentSlideIndex = (_currentSlideIndex + 1) % _playlist.Count;
        UpdatePreview();
    }

    private void OnPosDisplayStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // STAB-28: 忽略后台 60 秒调度心跳属性变更，避免每分钟在 UI 线程重复读盘解码海报原图
        if (e.PropertyName is nameof(PosDisplayState.SchedulerTickCount) or nameof(PosDisplayState.LastHeartbeatText))
        {
            return;
        }

        if (e.PropertyName == nameof(PosDisplayState.CartScrollRatio))
        {
            var ratio = _displayState?.CartScrollRatio ?? -1.0;
            if (ratio is >= 0.0 and <= 1.0)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && SplitLivePanel.Visibility == Visibility.Visible && PreviewCartScrollViewer.ScrollableHeight > 0.5)
                    {
                        PreviewCartScrollViewer.ScrollToVerticalOffset(PreviewCartScrollViewer.ScrollableHeight * ratio);
                    }
                });
            }
            return;
        }

        Dispatcher.InvokeAsync(UpdatePreview);
    }

    private void UpdatePreview()
    {
        if (!IsLoaded) return;

        if (int.TryParse(IntervalBox.Text.Trim(), out var sec) && sec is >= 3 and <= 60)
        {
            var desired = TimeSpan.FromSeconds(sec);
            if (_carouselTimer.Interval != desired) _carouselTimer.Interval = desired;
        }

        var enabled = EnabledCheck.IsChecked == true;
        if (!enabled)
        {
            SleepPreviewPanel.Visibility = Visibility.Visible;
            IdlePreviewPanel.Visibility = Visibility.Collapsed;
            SplitLivePanel.Visibility = Visibility.Collapsed;
            return;
        }

        SleepPreviewPanel.Visibility = Visibility.Collapsed;

        // 决定当前渲染状态：auto 时实时映射前台 POS 状态机
        string effectiveState;
        if (_previewMode == "auto")
        {
            if (_displayState is not null && string.Equals(_displayState.DisplayMode, "CASHIER", StringComparison.OrdinalIgnoreCase))
            {
                effectiveState = !string.IsNullOrWhiteSpace(_displayState.PaymentPromptText) ? "pay" : "cart";
            }
            else
            {
                effectiveState = "idle";
            }
        }
        else
        {
            effectiveState = _previewMode;
        }

        if (effectiveState == "idle")
        {
            IdlePreviewPanel.Visibility = Visibility.Visible;
            SplitLivePanel.Visibility = Visibility.Collapsed;
            var welcome = string.IsNullOrWhiteSpace(WelcomeTextBox.Text) ? "欢迎光临！" : WelcomeTextBox.Text.Trim();
            if (!string.Equals(PreviewWelcomeText.Text, welcome, StringComparison.Ordinal))
            {
                PreviewWelcomeText.Text = welcome;
                StartMarqueeAnimation();
            }
            else if (!_marqueeRunning)
            {
                StartMarqueeAnimation();
            }

            PreviewIntervalHint.Text = $"待机海报轮播间隔：{IntervalBox.Text.Trim()} 秒";

            if (_playlist.Count > 0)
            {
                _currentSlideIndex %= _playlist.Count;
                var bmp = LoadBitmap(_playlist[_currentSlideIndex]);
                PreviewPosterImage.Source = bmp;
                PreviewPosterImage.Visibility = bmp is not null ? Visibility.Visible : Visibility.Collapsed;
                PreviewPosterFallback.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                PreviewPosterImage.Source = null;
                PreviewPosterImage.Visibility = Visibility.Collapsed;
                PreviewPosterFallback.Visibility = Visibility.Visible;
            }
            return;
        }

        // 加购态 / 结算态（左右分屏 1:1 复刻：含脱敏会员名、原价划线、会员价、红色小计）
        IdlePreviewPanel.Visibility = Visibility.Collapsed;
        SplitLivePanel.Visibility = Visibility.Visible;

        List<DisplayCartLineView> lineViews;
        string maskedMember;
        decimal amount;

        if (_displayState is not null && _displayState.CartLines.Count > 0)
        {
            lineViews = _displayState.CartLines.Select(x => new DisplayCartLineView(x)).ToList();
            maskedMember = _displayState.MaskedMemberName;
            amount = _displayState.PaymentPromptAmount > 0m
                ? _displayState.PaymentPromptAmount
                : _displayState.CartLines.Sum(x => x.SubTotal);
        }
        else
        {
            // 预览演示态（1:1 复刻用户截图中的会员价划线效果）
            lineViews = [new DisplayCartLineView(new DisplayCartLineItem("日用卫生巾", 1m, 9.50m, 6.30m, 6.30m))];
            maskedMember = "绿**";
            amount = 6.30m;
        }

        LiveCartTitleText.Text = $"清单 ({lineViews.Count})";
        LiveCartLinesList.ItemsSource = lineViews;
        Dispatcher.BeginInvoke(new Action(() => PreviewCartScrollViewer.ScrollToEnd()), DispatcherPriority.Loaded);
        if (!string.IsNullOrWhiteSpace(maskedMember))
        {
            LiveMemberBadge.Visibility = Visibility.Visible;
            LiveMemberBadgeText.Text = maskedMember;
        }
        else
        {
            LiveMemberBadge.Visibility = Visibility.Collapsed;
        }

        LiveRightAmountText.Text = $"¥{amount:N2}";

        if (effectiveState == "pay")
        {
            LiveRightTitleText.Text = "请支付";
            LivePayQrSection.Visibility = Visibility.Visible;
            var defaultQrs = _qrItems.Where(x => x.IsDefault).ToList();
            PreviewQrList.ItemsSource = defaultQrs;
            PreviewQrEmptyHint.Visibility = defaultQrs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            LiveRightTitleText.Text = "订单总计";
            LivePayQrSection.Visibility = Visibility.Collapsed;
        }
    }

    private void StartMarqueeAnimation()
    {
        PreviewWelcomeText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textWidth = Math.Max(120, PreviewWelcomeText.DesiredSize.Width);
        const double trackWidth = 480;
        var durationSec = Math.Max(6, (trackWidth + textWidth) / 55.0);
        var anim = new DoubleAnimation
        {
            From = trackWidth,
            To = -textWidth,
            Duration = TimeSpan.FromSeconds(durationSec),
            RepeatBehavior = RepeatBehavior.Forever
        };
        _marqueeRunning = true;
        PreviewWelcomeText.BeginAnimation(Canvas.LeftProperty, anim);
    }

    private string CaptureFormSnapshot()
    {
        var qrSignature = string.Join("|", _qrItems.Select(x => $"{x.Name}\u001E{x.ImagePath}\u001E{(x.IsDefault ? "1" : "0")}"));
        return string.Join("\u001F",
            EnabledCheck.IsChecked == true ? "1" : "0",
            IntervalBox.Text,
            WelcomeTextBox.Text,
            PromoThresholdBox.Text,
            PromoTemplateBox.Text,
            string.Join("|", _library),
            string.Join("|", _playlist),
            qrSignature);
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateEnabledUi();
        UpdatePreview();
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePreview();
    }

    private void OnQrFieldChanged(object sender, TextChangedEventArgs e) { if (!_loading) UpdatePreview(); }
    private void OnQrOptionChanged(object sender, RoutedEventArgs e) { if (!_loading) UpdatePreview(); }

    private void OnPreviewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        _previewMode = mode;
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnAuto.Style = mode == "auto" ? soft : outline;
        BtnIdle.Style = mode == "idle" ? soft : outline;
        BtnCart.Style = mode == "cart" ? soft : outline;
        BtnPay.Style = mode == "pay" ? soft : outline;
        UpdatePreview();
    }

    private sealed record PlaylistCardItem(int OrderIndex, string RelativePath, BitmapImage? Thumbnail);
    private sealed record LibraryCardItem(string RelativePath, BitmapImage? Thumbnail, string ActionText, bool CanAdd);

    private sealed class DisplayCartLineView(DisplayCartLineItem item)
    {
        public string Name => item.Name;
        public string QtyText => $"x {item.Quantity:0.###}";
        public string OriginalPriceText => $"¥{item.OriginalPrice:N2}";
        public string ActualPriceText => $"¥{item.ActualPrice:N2}";
        public string SubTotalText => $"¥{item.SubTotal:N2}";
        public Visibility StrikethroughVisibility => item.OriginalPrice > item.ActualPrice ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed class QrCardItem : INotifyPropertyChanged
    {
        private string _name = string.Empty;
        private string _imagePath = string.Empty;
        private bool _isDefault;
        private BitmapImage? _thumbnail;

        public string Name
        {
            get => _name;
            set { if (_name != value) { _name = value; OnPropertyChanged(nameof(Name)); } }
        }

        public string ImagePath
        {
            get => _imagePath;
            set { if (_imagePath != value) { _imagePath = value; OnPropertyChanged(nameof(ImagePath)); } }
        }

        public bool IsDefault
        {
            get => _isDefault;
            set { if (_isDefault != value) { _isDefault = value; OnPropertyChanged(nameof(IsDefault)); } }
        }

        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            set { if (!ReferenceEquals(_thumbnail, value)) { _thumbnail = value; OnPropertyChanged(nameof(Thumbnail)); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
