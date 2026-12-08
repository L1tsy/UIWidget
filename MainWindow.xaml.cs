using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using OneUIWidget.Models;
using OneUIWidget.Services;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfPath = System.Windows.Shapes.Path;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace OneUIWidget;

public partial class MainWindow : Window
{
    private const double CollapsedWidth = 236;
    private const double PanelWidth = 260;
    private const double ExpandedWidth = CollapsedWidth + PanelWidth; // 496
    private const double BaseHeight = 210;
    private const double MiniPlayerHeight = 64;

    private double CurrentScale => Math.Clamp(_config.Scale, 0.5, 1.5);
    private double CurrentLogicalWidth => _expandDirection == ExpandDirection.None ? CollapsedWidth : ExpandedWidth;
    private double CurrentLogicalHeight => _config.ShowMiniPlayer ? BaseHeight + MiniPlayerHeight : BaseHeight;

    private enum ExpandDirection
    {
        None,
        Right,
        Left
    }

    private static readonly WpfColor[] DefaultAppColors =
    [
        WpfColor.FromRgb(30, 120, 255),  // One UI Blue
        WpfColor.FromRgb(0, 194, 209),   // Cyan
        WpfColor.FromRgb(0, 216, 102),   // One UI Green
        WpfColor.FromRgb(142, 149, 158)  // Muted Gray
    ];

    private WpfColor[] _currentAppColors = DefaultAppColors;
    private System.Windows.Media.FontFamily _currentFont = new("Segoe UI Variable Text, Segoe UI");

    private readonly WidgetConfig _config;
    private readonly ScreenTimeTracker _screenTimeTracker;
    private readonly DeviceBatteryService _batteryService;
    private readonly MediaPlayerService _mediaService;
    private readonly UpdateService _updateService;
    private readonly DispatcherTimer _uiTimer;

    private IntPtr _hwnd;
    private ExpandDirection _expandDirection = ExpandDirection.None;
    private bool _isAnimating;
    private bool _wasVisible = true;
    private DateTime _lastBatteryPollUtc = DateTime.MinValue;
    private DateTime _lastMediaPollUtc = DateTime.MinValue;
    private DateTime _lastScreenTimeUiUtc = DateTime.MinValue;
    private int _lastRenderedMinute = -1;

    private bool _isDragging;
    private WpfPoint _dragStartScreen;
    private double _dragStartLeft;
    private double _dragStartTop;

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Windows.Forms.ToolStripMenuItem? _lockMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _autostartMenuItem;

    public MainWindow()
    {
        InitializeComponent();

        _config = StateStorage.LoadConfig();
        _screenTimeTracker = new ScreenTimeTracker();
        _batteryService = new DeviceBatteryService(_config);
        _mediaService = new MediaPlayerService();
        _updateService = new UpdateService();
        _batteryService.PhoneBatteryUpdated += () =>
        {
            Dispatcher.BeginInvoke(RefreshBatteries);
        };

        ApplyScaleAndMiniPlayer(save: false);
        ApplyTheme(_config.Theme, save: false);
        RestorePosition();
        InitTrayIcon();

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _uiTimer.Tick += UiTimer_Tick;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32DesktopHelper.ConfigureAsDesktopWidget(this);
        ApplyTheme(_config.Theme, save: false);

        RefreshClock();
        RefreshBatteries();
        RefreshScreenTime();
        UpdateExpandArrowPreview();
        _uiTimer.Start();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _uiTimer.Stop();
        SavePosition();
        _screenTimeTracker.Dispose();
        _batteryService.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        bool visible = Win32DesktopHelper.IsWidgetVisible(_hwnd);
        if (!visible)
        {
            _wasVisible = false;
            return;
        }

        bool wokeUp = !_wasVisible;
        _wasVisible = true;

        RefreshClock();

        if (wokeUp || (DateTime.UtcNow - _lastBatteryPollUtc) >= TimeSpan.FromSeconds(30))
        {
            RefreshBatteries();
        }

        if (_expandDirection != ExpandDirection.None &&
            (wokeUp || (DateTime.UtcNow - _lastScreenTimeUiUtc) >= TimeSpan.FromSeconds(5)))
        {
            _lastScreenTimeUiUtc = DateTime.UtcNow;
            RefreshScreenTime();
        }

        if (_config.ShowMiniPlayer && (wokeUp || (DateTime.UtcNow - _lastMediaPollUtc) >= TimeSpan.FromSeconds(2)))
        {
            _ = RefreshMediaAsync();
        }
    }

    private async Task RefreshMediaAsync()
    {
        _lastMediaPollUtc = DateTime.UtcNow;
        var info = await _mediaService.GetCurrentTrackAsync();
        TrackTitleText.Text = info.Title;
        TrackArtistText.Text = info.Artist;
        TrackArtistText.Visibility = string.IsNullOrWhiteSpace(info.Artist) ? Visibility.Collapsed : Visibility.Visible;

        PlayPauseBtn.ApplyTemplate();
        if (PlayPauseBtn.Template.FindName("PlayPauseIcon", PlayPauseBtn) is TextBlock icon)
        {
            icon.Text = info.IsPlaying ? "⏸" : "▶";
        }
    }

    private void RefreshClock()
    {
        var now = DateTime.Now;
        if (now.Minute == _lastRenderedMinute) return;
        _lastRenderedMinute = now.Minute;

        ClockText.Text = now.ToString("HH:mm");
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var day = ru.DateTimeFormat.GetAbbreviatedDayName(now.DayOfWeek);
        var month = ru.DateTimeFormat.GetAbbreviatedMonthName(now.Month).TrimEnd('.');
        if (day.Length > 0)
            day = char.ToUpper(day[0], ru) + day[1..];
        DateText.Text = $"{day}, {now.Day} {month}";
    }

    private void RefreshBatteries()
    {
        _lastBatteryPollUtc = DateTime.UtcNow;
        var snap = _batteryService.ReadSnapshot();

        LaptopArc.UpdateValue(snap.HasSystemBattery ? snap.SystemPercent : 100, snap.SystemCharging);
        LaptopArc.ToolTip = snap.HasSystemBattery
            ? $"Ноутбук: {snap.SystemPercent}%{(snap.SystemCharging ? " (зарядка)" : "")}"
            : "ПК (питание от сети · 100%)";

        PhoneArc.UpdateValue(snap.HasPhoneBattery ? snap.PhonePercent : null, snap.PhoneCharging);
        if (snap.HasPhoneBattery)
        {
            var updatedLocal = _config.LastPhoneUpdatedUtc?.ToLocalTime().ToString("HH:mm") ?? "--:--";
            PhoneArc.ToolTip = $"Телефон: {snap.PhonePercent}%{(snap.PhoneCharging ? " (зарядка)" : "")} · обн. {updatedLocal}";
        }
        else
        {
            PhoneArc.ToolTip = $"Телефон не синхронизирован ({_batteryService.BluetoothStatus})";
        }

        HeadphonesArc.UpdateValue(snap.HasHeadphonesBattery ? snap.HeadphonesPercent : null, false);
        HeadphonesArc.ToolTip = snap.HasHeadphonesBattery
            ? $"{snap.HeadphonesName}: {snap.HeadphonesPercent}%"
            : "Наушники не подключены или не отдают заряд";
    }

    private void RefreshScreenTime()
    {
        var (totalSec, topApps) = _screenTimeTracker.GetSnapshot(4);
        TotalScreenTimeText.Text = FormatDuration(totalSec);

        AppsListPanel.Children.Clear();
        DonutCanvas.Children.Clear();

        if (topApps.Count == 0 || totalSec <= 0)
        {
            AppsListPanel.Children.Add(new TextBlock
            {
                Text = "Пока нет данных",
                Foreground = new SolidColorBrush(WpfColor.FromArgb(140, 255, 255, 255)),
                FontSize = 12,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI")
            });
            DrawEmptyDonut();
            return;
        }

        for (int i = 0; i < topApps.Count; i++)
        {
            var (name, sec) = topApps[i];
            var color = _currentAppColors[i % _currentAppColors.Length];

            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pill = new WpfRectangle
            {
                Width = 3.5,
                Height = 13,
                RadiusX = 1.75,
                RadiusY = 1.75,
                Fill = new SolidColorBrush(color),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pill, 0);

            var label = new TextBlock
            {
                Text = $"{name} · {FormatDurationShort(sec)}",
                Foreground = new SolidColorBrush(WpfColor.FromArgb(235, 255, 255, 255)),
                FontSize = 12,
                FontFamily = _currentFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);

            row.Children.Add(pill);
            row.Children.Add(label);
            AppsListPanel.Children.Add(row);
        }

        DrawDonutChart(topApps, totalSec);
    }

    private void DrawEmptyDonut()
    {
        var ring = new System.Windows.Shapes.Ellipse
        {
            Width = 68,
            Height = 68,
            Stroke = new SolidColorBrush(WpfColor.FromArgb(55, 255, 255, 255)),
            StrokeThickness = 11
        };
        Canvas.SetLeft(ring, 4);
        Canvas.SetTop(ring, 4);
        DonutCanvas.Children.Add(ring);
    }

    private void DrawDonutChart(List<(string Name, long Seconds)> topApps, long totalSec)
    {
        const double cx = 38;
        const double cy = 38;
        const double radius = 28;
        double startAngle = -90.0;

        long topSum = topApps.Sum(a => a.Seconds);
        long denom = Math.Max(1, Math.Max(totalSec, topSum));

        for (int i = 0; i < topApps.Count; i++)
        {
            double fraction = (double)topApps[i].Seconds / denom;
            double sweep = Math.Max(6.0, fraction * 360.0);
            if (startAngle + sweep > 270.0)
                sweep = 270.0 - startAngle;
            if (sweep <= 0.5) continue;

            var path = new WpfPath
            {
                Stroke = new SolidColorBrush(_currentAppColors[i % _currentAppColors.Length]),
                StrokeThickness = 11,
                StrokeStartLineCap = PenLineCap.Flat,
                StrokeEndLineCap = PenLineCap.Flat,
                Data = BuildArcGeometry(cx, cy, radius, startAngle, sweep >= 359.5 ? 359.5 : sweep)
            };
            DonutCanvas.Children.Add(path);
            startAngle += sweep;
        }
    }

    private static Geometry BuildArcGeometry(double cx, double cy, double r, double startAngleDeg, double sweepAngleDeg)
    {
        double startRad = startAngleDeg * Math.PI / 180.0;
        double endRad = (startAngleDeg + sweepAngleDeg) * Math.PI / 180.0;

        var start = new WpfPoint(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
        var end = new WpfPoint(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));
        bool isLargeArc = sweepAngleDeg > 180.0;

        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new WpfSize(r, r),
            IsLargeArc = isLargeArc,
            SweepDirection = SweepDirection.Clockwise
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshClock();
        RefreshBatteries();
        if (_expandDirection != ExpandDirection.None)
        {
            _lastScreenTimeUiUtc = DateTime.UtcNow;
            RefreshScreenTime();
        }
        AnimateRefreshIcon();

        if (_config.ShowMiniPlayer)
        {
            _ = RefreshMediaAsync();
        }
        if (await _batteryService.RequestPhoneBatteryAsync())
        {
            RefreshBatteries();
        }
    }

    private async void PrevTrackBtn_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.PreviousAsync();
        await Task.Delay(250);
        await RefreshMediaAsync();
    }

    private async void PlayPauseBtn_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.PlayPauseAsync();
        await Task.Delay(150);
        await RefreshMediaAsync();
    }

    private async void NextTrackBtn_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.NextAsync();
        await Task.Delay(250);
        await RefreshMediaAsync();
    }

    private void AnimateRefreshIcon()
    {
        RefreshButton.ApplyTemplate();
        if (RefreshButton.Template.FindName("RefreshRotate", RefreshButton) is RotateTransform rot)
        {
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(360))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            rot.BeginAnimation(RotateTransform.AngleProperty, anim);
        }
    }

    private void ExpandButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleExpand();
    }

    private void ToggleExpand()
    {
        if (_isAnimating) return;

        if (_expandDirection != ExpandDirection.None)
        {
            CollapsePanel();
            return;
        }

        var preferred = GetAvailableExpandDirection();
        double scale = CurrentScale;
        if (preferred == ExpandDirection.Right)
        {
            _expandDirection = ExpandDirection.Right;
            Width = ExpandedWidth * scale;
            RootCard.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            MainSection.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            SectionDivider.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            SectionDivider.Margin = new Thickness(CollapsedWidth, 0, 0, 0);
            ScreenTimeSection.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            ScreenTimeSection.Margin = new Thickness(CollapsedWidth, 0, 0, 0);

            SetChevronAngle(180);
            AnimateOpen();
        }
        else if (preferred == ExpandDirection.Left)
        {
            _expandDirection = ExpandDirection.Left;
            Left -= PanelWidth * scale;
            Width = ExpandedWidth * scale;
            RootCard.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            MainSection.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            SectionDivider.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            SectionDivider.Margin = new Thickness(0, 0, CollapsedWidth, 0);
            ScreenTimeSection.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            ScreenTimeSection.Margin = new Thickness(0, 0, CollapsedWidth, 0);

            SetChevronAngle(0);
            AnimateOpen();
        }
        else
        {
            FlashNoSpaceWarning();
        }
    }

    private ExpandDirection GetAvailableExpandDirection()
    {
        double scale = CurrentScale;
        double mainLeft = _expandDirection == ExpandDirection.Left ? Left + PanelWidth * scale : Left;
        var workArea = Win32DesktopHelper.GetMonitorWorkAreaWpf(
            this, mainLeft, Top, CollapsedWidth * scale, CurrentLogicalHeight * scale);

        if (mainLeft + ExpandedWidth * scale <= workArea.Right)
            return ExpandDirection.Right;
        if (mainLeft - PanelWidth * scale >= workArea.Left)
            return ExpandDirection.Left;
        return ExpandDirection.None;
    }

    private void UpdateExpandArrowPreview()
    {
        if (_expandDirection == ExpandDirection.Right)
        {
            SetChevronAngle(180);
            ExpandButton.Opacity = 1.0;
            return;
        }
        if (_expandDirection == ExpandDirection.Left)
        {
            SetChevronAngle(0);
            ExpandButton.Opacity = 1.0;
            return;
        }

        var dir = GetAvailableExpandDirection();
        if (dir == ExpandDirection.Right)
        {
            SetChevronAngle(0);
            ExpandButton.Opacity = 1.0;
            ExpandButton.ToolTip = "Открыть время экрана (справа)";
        }
        else if (dir == ExpandDirection.Left)
        {
            SetChevronAngle(180);
            ExpandButton.Opacity = 1.0;
            ExpandButton.ToolTip = "Открыть время экрана (слева)";
        }
        else
        {
            ExpandButton.Opacity = 0.35;
            ExpandButton.ToolTip = "Недостаточно места для раскрытия";
        }
    }

    private void SetChevronAngle(double angle)
    {
        ExpandButton.ApplyTemplate();
        if (ExpandButton.Template.FindName("ChevronRotate", ExpandButton) is RotateTransform rot)
        {
            rot.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(angle, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private void AnimateOpen()
    {
        _isAnimating = true;
        RefreshScreenTime();
        SectionDivider.Visibility = Visibility.Visible;
        ScreenTimeSection.Visibility = Visibility.Visible;

        var widthAnim = new DoubleAnimation(CollapsedWidth, ExpandedWidth, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        widthAnim.Completed += (_, _) =>
        {
            _isAnimating = false;
            UpdateExpandArrowPreview();
        };

        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
        {
            BeginTime = TimeSpan.FromMilliseconds(40),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        RootCard.BeginAnimation(WidthProperty, widthAnim);
        ScreenTimeSection.BeginAnimation(OpacityProperty, fadeAnim);
    }

    private void CollapsePanel()
    {
        if (_expandDirection == ExpandDirection.None || _isAnimating) return;

        _isAnimating = true;
        var closingDir = _expandDirection;

        var fadeAnim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        var widthAnim = new DoubleAnimation(ExpandedWidth, CollapsedWidth, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        widthAnim.Completed += (_, _) =>
        {
            double scale = CurrentScale;
            if (closingDir == ExpandDirection.Left)
            {
                Left += PanelWidth * scale;
            }

            _expandDirection = ExpandDirection.None;
            SectionDivider.Visibility = Visibility.Collapsed;
            ScreenTimeSection.Visibility = Visibility.Collapsed;
            ScreenTimeSection.Opacity = 0;

            RootCard.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            MainSection.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            Width = CollapsedWidth * scale;
            _isAnimating = false;
            UpdateExpandArrowPreview();
        };

        ScreenTimeSection.BeginAnimation(OpacityProperty, fadeAnim);
        RootCard.BeginAnimation(WidthProperty, widthAnim);
    }

    private void FlashNoSpaceWarning()
    {
        var original = ExpandButton.Background;
        ExpandButton.Background = new SolidColorBrush(WpfColor.FromArgb(140, 255, 82, 82));
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            ExpandButton.Background = original;
        };
        t.Start();
    }

    // Dragging support
    private void RootCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.IsLocked) return;
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;

        _isDragging = true;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragStartLeft = Left;
        _dragStartTop = Top;
        RootCard.CaptureMouse();
    }

    private void RootCard_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        var current = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        Left = _dragStartLeft + (current.X - _dragStartScreen.X) / scaleX;
        Top = _dragStartTop + (current.Y - _dragStartScreen.Y) / scaleY;
        UpdateExpandArrowPreview();
    }

    private void RootCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        RootCard.ReleaseMouseCapture();
        if (_config.SnapToEdges)
        {
            SnapCurrentPosition();
        }
        SavePosition();
        UpdateExpandArrowPreview();
        Win32DesktopHelper.SendToBottom(_hwnd);
    }

    private void SnapCurrentPosition()
    {
        const double edgeMargin = 20;
        const double snapThreshold = 26;
        const double gridStep = 12;

        double winW = CurrentLogicalWidth * CurrentScale;
        double winH = CurrentLogicalHeight * CurrentScale;
        var work = Win32DesktopHelper.GetMonitorWorkAreaWpf(this, Left, Top, winW, winH);

        double snappedLeft = Left;
        double snappedTop = Top;

        // Snap horizontally to left/right screen edges or 12px grid
        if (Math.Abs(Left - (work.Left + edgeMargin)) <= snapThreshold)
            snappedLeft = work.Left + edgeMargin;
        else if (Math.Abs((Left + winW) - (work.Right - edgeMargin)) <= snapThreshold)
            snappedLeft = work.Right - edgeMargin - winW;
        else
            snappedLeft = Math.Round(Left / gridStep) * gridStep;

        // Snap vertically to top/bottom screen edges or 12px grid
        if (Math.Abs(Top - (work.Top + edgeMargin)) <= snapThreshold)
            snappedTop = work.Top + edgeMargin;
        else if (Math.Abs((Top + winH) - (work.Bottom - edgeMargin)) <= snapThreshold)
            snappedTop = work.Bottom - edgeMargin - winH;
        else
            snappedTop = Math.Round(Top / gridStep) * gridStep;

        Left = Math.Clamp(snappedLeft, work.Left, Math.Max(work.Left, work.Right - winW));
        Top = Math.Clamp(snappedTop, work.Top, Math.Max(work.Top, work.Bottom - winH));
    }

    private void WidgetContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        CtxLockItem.Header = _config.IsLocked ? "Открепить позицию" : "Закрепить позицию";
        CtxSnapItem.IsChecked = _config.SnapToEdges;
        CtxMiniPlayerItem.IsChecked = _config.ShowMiniPlayer;
        CtxToggleExpandItem.Header = _expandDirection == ExpandDirection.None
            ? "Открыть время экрана"
            : "Скрыть время экрана";

        foreach (var item in CtxScaleMenu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (double.TryParse(item.Tag?.ToString(), CultureInfo.InvariantCulture, out var val))
            {
                item.IsChecked = Math.Abs(val - CurrentScale) < 0.01;
            }
        }

        UpdateThemeMenuChecks(CtxThemeMenu, _config.Theme);
    }

    private static void UpdateThemeMenuChecks(System.Windows.Controls.MenuItem parent, string activeTheme)
    {
        foreach (var item in parent.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (item.Items.Count > 0)
            {
                UpdateThemeMenuChecks(item, activeTheme);
            }
            else if (item.Tag is string tag)
            {
                item.IsChecked = string.Equals(tag, activeTheme, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private void CtxTheme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem item && item.Tag is string themeId)
        {
            ApplyTheme(themeId, save: true);
        }
    }

    private void UpdateScreenTimeHeaderLabel()
    {
        if (ScreenTimeHeaderText is null) return;
        if (CurrentScale < 0.75)
        {
            ScreenTimeHeaderText.Text = "Время экр.";
            ScreenTimeHeaderText.FontSize = 12;
        }
        else if (string.Equals(_config.Theme, "nothing", StringComparison.OrdinalIgnoreCase))
        {
            ScreenTimeHeaderText.Text = "Экранное время";
            ScreenTimeHeaderText.FontSize = 11.5;
        }
        else
        {
            ScreenTimeHeaderText.Text = "Экранное время";
            ScreenTimeHeaderText.FontSize = 13;
        }
    }

    private void ApplyTheme(string themeId, bool save)
    {
        _config.Theme = themeId;

        var winFont = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
        var appleFont = new System.Windows.Media.FontFamily("pack://application:,,,/Fonts/#Inter");
        var monoFont = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI");
        var nothingDisplayFont = new System.Windows.Media.FontFamily("pack://application:,,,/Fonts/#Ndot 57");
        var nothingBodyFont = new System.Windows.Media.FontFamily("pack://application:,,,/Fonts/#DotGothic16");

        (WpfColor bg, WpfColor border, double borderThickness, double radius, WpfColor accent,
         bool closedRing, bool dotted, double thickness, double clockSize, FontWeight clockWeight,
         System.Windows.Media.FontFamily displayFont, System.Windows.Media.FontFamily bodyFont,
         WpfColor[] palette, bool liquidGlass) = themeId switch
        {
            "macos" => (
                WpfColor.FromArgb(88, 30, 34, 46),
                WpfColor.FromArgb(135, 255, 255, 255),
                1.3, 24,
                WpfColor.FromRgb(48, 209, 88),
                true, false, 4.0, 35, FontWeights.Light, appleFont, appleFont,
                new[] { WpfColor.FromRgb(10, 132, 255), WpfColor.FromRgb(48, 209, 88), WpfColor.FromRgb(255, 159, 10), WpfColor.FromRgb(191, 90, 242) },
                true),
            "win11" => (
                WpfColor.FromArgb(204, 30, 31, 36),
                WpfColor.FromArgb(62, 255, 255, 255),
                1.0, 8,
                WpfColor.FromRgb(96, 205, 255),
                true, false, 4.2, 34, FontWeights.SemiBold, winFont, winFont,
                new[] { WpfColor.FromRgb(0, 120, 212), WpfColor.FromRgb(96, 205, 255), WpfColor.FromRgb(76, 194, 255), WpfColor.FromRgb(158, 164, 173) },
                false),
            "nothing" => (
                WpfColor.FromArgb(235, 9, 9, 11),
                WpfColor.FromArgb(90, 255, 255, 255),
                1.2, 20,
                WpfColor.FromRgb(215, 25, 33),
                true, true, 4.8, 34, FontWeights.Normal, nothingDisplayFont, nothingBodyFont,
                new[] { WpfColor.FromRgb(215, 25, 33), WpfColor.FromRgb(245, 245, 245), WpfColor.FromRgb(150, 150, 155), WpfColor.FromRgb(85, 85, 90) },
                false),
            "linux-ubuntu" => (
                WpfColor.FromArgb(172, 44, 0, 30),
                WpfColor.FromArgb(95, 233, 84, 32),
                1.3, 14,
                WpfColor.FromRgb(233, 84, 32),
                false, false, 4.8, 32, FontWeights.SemiBold, monoFont, monoFont,
                new[] { WpfColor.FromRgb(233, 84, 32), WpfColor.FromRgb(246, 153, 63), WpfColor.FromRgb(192, 97, 203), WpfColor.FromRgb(154, 153, 150) },
                false),
            "linux-fedora" => (
                WpfColor.FromArgb(172, 24, 32, 48),
                WpfColor.FromArgb(95, 81, 162, 218),
                1.3, 12,
                WpfColor.FromRgb(81, 162, 218),
                true, false, 4.4, 32, FontWeights.SemiBold, monoFont, monoFont,
                new[] { WpfColor.FromRgb(60, 110, 180), WpfColor.FromRgb(81, 162, 218), WpfColor.FromRgb(120, 194, 235), WpfColor.FromRgb(154, 160, 166) },
                false),
            "linux-debian" => (
                WpfColor.FromArgb(172, 26, 22, 28),
                WpfColor.FromArgb(95, 215, 10, 83),
                1.3, 12,
                WpfColor.FromRgb(215, 10, 83),
                false, false, 4.8, 32, FontWeights.SemiBold, monoFont, monoFont,
                new[] { WpfColor.FromRgb(215, 10, 83), WpfColor.FromRgb(240, 84, 128), WpfColor.FromRgb(245, 245, 245), WpfColor.FromRgb(140, 140, 145) },
                false),
            "linux-cachyos" => (
                WpfColor.FromArgb(172, 20, 24, 36),
                WpfColor.FromArgb(100, 0, 212, 170),
                1.3, 12,
                WpfColor.FromRgb(0, 212, 170),
                true, false, 4.4, 32, FontWeights.SemiBold, monoFont, monoFont,
                new[] { WpfColor.FromRgb(0, 212, 170), WpfColor.FromRgb(137, 180, 250), WpfColor.FromRgb(203, 166, 247), WpfColor.FromRgb(166, 227, 161) },
                false),
            _ => (
                WpfColor.FromArgb(120, 24, 23, 26),
                WpfColor.FromArgb(51, 255, 255, 255),
                1.0, 28,
                WpfColor.FromRgb(0, 216, 102),
                false, false, 5.5, 36, FontWeights.SemiBold, winFont, winFont, DefaultAppColors,
                false)
        };

        _currentAppColors = palette;
        _currentFont = bodyFont;

        RootCard.Background = new SolidColorBrush(bg);
        if (liquidGlass)
        {
            RootCard.BorderBrush = new LinearGradientBrush(
                WpfColor.FromArgb(180, 255, 255, 255),
                WpfColor.FromArgb(80, 255, 255, 255),
                new WpfPoint(0, 0),
                new WpfPoint(1, 1));
            GlassSheen.CornerRadius = new CornerRadius(radius);
            GlassSheen.Visibility = Visibility.Visible;
        }
        else
        {
            RootCard.BorderBrush = new SolidColorBrush(border);
            GlassSheen.Visibility = Visibility.Collapsed;
        }

        Win32DesktopHelper.SetBlurBehind(_hwnd, liquidGlass);

        RootCard.BorderThickness = new Thickness(borderThickness);
        RootCard.CornerRadius = new CornerRadius(radius);

        ClockText.FontFamily = displayFont;
        ClockText.FontSize = clockSize;
        ClockText.FontWeight = clockWeight;
        TotalScreenTimeText.FontFamily = bodyFont;

        DateText.FontFamily = bodyFont;
        ScreenTimeHeaderText.FontFamily = bodyFont;
        TrackTitleText.FontFamily = bodyFont;
        TrackArtistText.FontFamily = bodyFont;

        LaptopArc.SetThemeStyle(accent, closedRing, dotted, thickness, displayFont);
        PhoneArc.SetThemeStyle(accent, closedRing, dotted, thickness, displayFont);
        HeadphonesArc.SetThemeStyle(accent, closedRing, dotted, thickness, displayFont);

        UpdateScreenTimeHeaderLabel();
        RefreshScreenTime();

        if (save)
        {
            StateStorage.SaveConfig(_config);
        }
    }

    private void CtxMiniPlayerItem_Click(object sender, RoutedEventArgs e)
    {
        _config.ShowMiniPlayer = CtxMiniPlayerItem.IsChecked;
        ApplyScaleAndMiniPlayer(save: true);
        if (_config.ShowMiniPlayer)
        {
            _ = RefreshMediaAsync();
        }
    }

    private void CtxScale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem item &&
            double.TryParse(item.Tag?.ToString(), CultureInfo.InvariantCulture, out var newScale))
        {
            _config.Scale = newScale;
            ApplyScaleAndMiniPlayer(save: true);
            UpdateExpandArrowPreview();
        }
    }

    private void ApplyScaleAndMiniPlayer(bool save)
    {
        double scale = CurrentScale;
        CardScale.ScaleX = scale;
        CardScale.ScaleY = scale;

        MiniPlayerSection.Visibility = _config.ShowMiniPlayer ? Visibility.Visible : Visibility.Collapsed;
        RootCard.Height = CurrentLogicalHeight;
        Width = CurrentLogicalWidth * scale;
        Height = CurrentLogicalHeight * scale;

        UpdateScreenTimeHeaderLabel();

        if (save)
        {
            StateStorage.SaveConfig(_config);
        }
    }

    private async void CtxCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckAndApplyUpdatesAsync();
    }

    private async Task CheckAndApplyUpdatesAsync()
    {
        var result = await _updateService.CheckForUpdateAsync(_config.LastInstalledAssetUpdatedAt);
        if (!result.HasUpdate || string.IsNullOrWhiteSpace(result.DownloadUrl))
        {
            System.Windows.MessageBox.Show(result.Message, "OneUI Widget — Обновления", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            "Доступна новая версия UI Widget на GitHub!\nСкачать и обновить сейчас?",
            "UI Widget — Обновление",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        bool started = await _updateService.DownloadAndApplyUpdateAsync(result.DownloadUrl);
        if (started)
        {
            _config.LastInstalledAssetUpdatedAt = result.UpdatedAtIso;
            StateStorage.SaveConfig(_config);
            Close();
        }
        else
        {
            System.Windows.MessageBox.Show("Не удалось скачать обновление.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CtxLockItem_Click(object sender, RoutedEventArgs e)
    {
        SetLocked(!_config.IsLocked);
    }

    private void CtxSnapItem_Click(object sender, RoutedEventArgs e)
    {
        _config.SnapToEdges = CtxSnapItem.IsChecked;
        StateStorage.SaveConfig(_config);
    }

    private void CtxToggleExpandItem_Click(object sender, RoutedEventArgs e)
    {
        ToggleExpand();
    }

    private void CtxResetPosition_Click(object sender, RoutedEventArgs e)
    {
        CollapsePanel();
        _config.Left = null;
        _config.Top = null;
        RestorePosition();
        SavePosition();
        UpdateExpandArrowPreview();
    }

    private void CtxExit_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SetLocked(bool locked)
    {
        _config.IsLocked = locked;
        if (_lockMenuItem is not null)
        {
            _lockMenuItem.Checked = locked;
        }
        StateStorage.SaveConfig(_config);
    }

    private static bool IsInsideButton(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is System.Windows.Controls.Button) return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void RestorePosition()
    {
        var work = SystemParameters.WorkArea;
        if (_config.Left.HasValue && _config.Top.HasValue)
        {
            Left = _config.Left.Value;
            Top = _config.Top.Value;
        }
        else
        {
            Left = Math.Max(work.Left + 24, work.Right - CollapsedWidth - 28);
            Top = work.Top + 28;
        }
    }

    private void SavePosition()
    {
        double mainLeft = _expandDirection == ExpandDirection.Left
            ? Left + PanelWidth * CurrentScale
            : Left;
        _config.Left = mainLeft;
        _config.Top = Top;
        StateStorage.SaveConfig(_config);
    }

    private void InitTrayIcon()
    {
        Icon trayIconImg = SystemIcons.Application;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                trayIconImg = System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? SystemIcons.Application;
            }
        }
        catch { }

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "UI Widget",
            Icon = trayIconImg,
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();

        menu.Items.Add("Открыть / скрыть время экрана", null, (_, _) => Dispatcher.Invoke(ToggleExpand));

        _lockMenuItem = new System.Windows.Forms.ToolStripMenuItem("Закрепить позицию")
        {
            Checked = _config.IsLocked,
            CheckOnClick = true
        };
        _lockMenuItem.CheckedChanged += (_, _) =>
        {
            _config.IsLocked = _lockMenuItem.Checked;
            StateStorage.SaveConfig(_config);
        };
        menu.Items.Add(_lockMenuItem);

        _autostartMenuItem = new System.Windows.Forms.ToolStripMenuItem("Автозапуск с Windows")
        {
            Checked = IsAutostartEnabled(),
            CheckOnClick = true
        };
        _autostartMenuItem.CheckedChanged += (_, _) =>
        {
            SetAutostart(_autostartMenuItem.Checked);
        };
        menu.Items.Add(_autostartMenuItem);

        menu.Items.Add("URL для синхронизации телефона", null, (_, _) => ShowPhoneSyncInfo());
        menu.Items.Add("Проверить обновления", null, (_, _) => Dispatcher.Invoke(() => _ = CheckAndApplyUpdatesAsync()));
        menu.Items.Add("Сбросить позицию", null, (_, _) => Dispatcher.Invoke(() =>
        {
            CollapsePanel();
            _config.Left = null;
            _config.Top = null;
            RestorePosition();
            SavePosition();
        }));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(Close));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ToggleExpand);
    }

    private void ShowPhoneSyncInfo()
    {
        var ip = GetLocalIPv4() ?? "IP_ВАШЕГО_ПК";
        var url = $"http://{ip}:{_config.PhoneHttpPort}/phone?battery=85&charging=false";
        System.Windows.MessageBox.Show(
            $"Android: используйте приложение UIBatterySync.apk (по Bluetooth, без Wi-Fi) или MacroDroid.\n\n" +
            $"iPhone (iOS): откройте встроенное приложение «Команды» (Shortcuts) → Автоматизация →\n" +
            $"Уровень заряда (или Зарядное устройство) → действие «Получить содержимое URL»:\n{url}\n" +
            $"(вместо 85 подставьте переменную «Уровень заряда»).",
            "Синхронизация Android / iPhone — UI Widget",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static string? GetLocalIPv4()
    {
        try
        {
            foreach (var addr in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                    return addr.ToString();
            }
        }
        catch { }
        return null;
    }

    private static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            return key?.GetValue("OneUIWidget") is string;
        }
        catch { return false; }
    }

    private static void SetAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key is null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                    key.SetValue("OneUIWidget", $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue("OneUIWidget", false);
            }
        }
        catch { }
    }

    private static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds < 60) return $"{totalSeconds} сек";
        var mins = totalSeconds / 60;
        if (mins < 60) return $"{mins} мин";
        var hours = mins / 60;
        var remMins = mins % 60;
        return remMins > 0 ? $"{hours} ч {remMins} мин" : $"{hours} ч";
    }

    private static string FormatDurationShort(long totalSeconds)
    {
        if (totalSeconds < 60) return $"{totalSeconds}с";
        var mins = totalSeconds / 60;
        if (mins < 60) return $"{mins}м";
        var hours = mins / 60;
        var remMins = mins % 60;
        return remMins > 0 ? $"{hours}ч {remMins}м" : $"{hours}ч";
    }
}
