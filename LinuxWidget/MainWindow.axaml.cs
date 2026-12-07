using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using OneUIWidget.Linux.Services;

namespace OneUIWidget.Linux;

public partial class MainWindow : Window
{
    private const double CollapsedWidth = 236;
    private const double PanelWidth = 260;
    private const double ExpandedWidth = CollapsedWidth + PanelWidth;
    private const double BaseHeight = 210;
    private const double MiniPlayerHeight = 64;

    private readonly LinuxWidgetConfig _config;
    private readonly LinuxSystemService _sys;
    private readonly LinuxScreenTime _screenTime;
    private readonly DispatcherTimer _timer;

    private bool _isExpanded;
    private bool _expandedLeft;
    private int _tickCounter;

    public MainWindow()
    {
        InitializeComponent();

        _config = LinuxStorage.LoadConfig();
        _screenTime = LinuxStorage.LoadScreenTime();
        _sys = new LinuxSystemService(_config);
        _sys.PhoneUpdated += () => Dispatcher.UIThread.Post(RefreshBatteries);

        ApplyTheme(_config.Theme, save: false);
        ApplyScaleAndMiniPlayer(save: false);

        if (_config.X.HasValue && _config.Y.HasValue)
        {
            Position = new PixelPoint(_config.X.Value, _config.Y.Value);
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += Timer_Tick;
        _timer.Start();

        RefreshClock();
        RefreshBatteries();
        RefreshScreenTime();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        LinuxStorage.SaveScreenTime(_screenTime);
        _sys.Dispose();
        base.OnClosed(e);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        RefreshClock();

        var activeApp = LinuxSystemService.GetActiveAppName();
        if (!string.IsNullOrWhiteSpace(activeApp))
        {
            _screenTime.AppSeconds.TryGetValue(activeApp, out var prev);
            _screenTime.AppSeconds[activeApp] = prev + 1;
        }

        _tickCounter++;
        if (_tickCounter % 15 == 0)
        {
            LinuxStorage.SaveScreenTime(_screenTime);
            RefreshBatteries();
        }
        if (_isExpanded) RefreshScreenTime();
        if (_config.ShowMiniPlayer && _tickCounter % 2 == 0) RefreshMedia();
    }

    private void RefreshClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var day = ru.DateTimeFormat.GetAbbreviatedDayName(now.DayOfWeek);
        var month = ru.DateTimeFormat.GetAbbreviatedMonthName(now.Month).TrimEnd('.');
        if (day.Length > 0) day = char.ToUpper(day[0], ru) + day[1..];
        DateText.Text = $"{day}, {now.Day} {month}";
    }

    private void RefreshBatteries()
    {
        var snap = _sys.ReadBatteries();
        int sysPct = snap.HasSystemBattery ? snap.SystemPercent : 100;
        LaptopArc.SweepAngle = 270.0 * (sysPct / 100.0);
        LaptopText.Text = snap.SystemCharging ? $"{sysPct}%⚡" : $"{sysPct}";

        if (snap.HasPhoneBattery)
        {
            PhoneArc.SweepAngle = 270.0 * (snap.PhonePercent / 100.0);
            PhoneText.Text = snap.PhoneCharging ? $"{snap.PhonePercent}%⚡" : $"{snap.PhonePercent}";
        }
        else
        {
            PhoneArc.SweepAngle = 0;
            PhoneText.Text = "--";
        }

        if (snap.HasHeadphones)
        {
            HeadphonesArc.SweepAngle = 270.0 * (snap.HeadphonesPercent / 100.0);
            HeadphonesText.Text = $"{snap.HeadphonesPercent}";
        }
        else
        {
            HeadphonesArc.SweepAngle = 0;
            HeadphonesText.Text = "--";
        }
    }

    private void RefreshScreenTime()
    {
        var total = _screenTime.TotalSeconds;
        TotalScreenTimeText.Text = total < 60 ? $"{total} сек" : $"{total / 60} мин";

        AppsListPanel.Children.Clear();
        var top = _screenTime.AppSeconds.OrderByDescending(kv => kv.Value).Take(4).ToList();
        if (top.Count == 0)
        {
            AppsListPanel.Children.Add(new TextBlock { Text = "Нет данных", Foreground = Brushes.Gray, FontSize = 12 });
            return;
        }

        foreach (var (name, sec) in top)
        {
            AppsListPanel.Children.Add(new TextBlock
            {
                Text = $"{name} · {(sec < 60 ? $"{sec}с" : $"{sec / 60}м")}",
                Foreground = Brushes.White,
                FontSize = 12
            });
        }
    }

    private void RefreshMedia()
    {
        var info = _sys.ReadMedia();
        TrackTitleText.Text = info.Title;
        TrackArtistText.Text = info.Artist;
        PlayPauseBtn.Content = info.IsPlaying ? "⏸" : "▶";
    }

    private void RootCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_config.IsLocked && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
            _config.X = Position.X;
            _config.Y = Position.Y;
            LinuxStorage.SaveConfig(_config);
        }
    }

    private void ExpandBtn_Click(object? sender, RoutedEventArgs e)
    {
        double scale = Math.Clamp(_config.Scale, 0.75, 1.5);
        if (_isExpanded)
        {
            if (_expandedLeft)
                Position = new PixelPoint(Position.X + (int)Math.Round(PanelWidth * scale), Position.Y);
            _isExpanded = false;
            _expandedLeft = false;
            SectionDivider.IsVisible = false;
            ScreenTimeSection.IsVisible = false;
            MainSection.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            RootCard.Width = CollapsedWidth;
            Width = CollapsedWidth * scale;
            ExpandBtn.Content = "›";
            return;
        }

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var work = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);

        bool canRight = Position.X + ExpandedWidth * scale <= work.Right;
        bool canLeft = Position.X - PanelWidth * scale >= work.X;
        if (!canRight && !canLeft) return;

        _isExpanded = true;
        _expandedLeft = !canRight;

        if (_expandedLeft)
        {
            Position = new PixelPoint(Position.X - (int)Math.Round(PanelWidth * scale), Position.Y);
            MainSection.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            SectionDivider.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            SectionDivider.Margin = new Thickness(0, 0, CollapsedWidth, 0);
            ScreenTimeSection.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            ScreenTimeSection.Margin = new Thickness(0);
            ExpandBtn.Content = "‹";
        }
        else
        {
            MainSection.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            SectionDivider.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            SectionDivider.Margin = new Thickness(CollapsedWidth, 0, 0, 0);
            ScreenTimeSection.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            ScreenTimeSection.Margin = new Thickness(CollapsedWidth, 0, 0, 0);
            ExpandBtn.Content = "‹";
        }

        RootCard.Width = ExpandedWidth;
        Width = ExpandedWidth * scale;
        SectionDivider.IsVisible = true;
        ScreenTimeSection.IsVisible = true;
        RefreshScreenTime();
    }

    private void RefreshBtn_Click(object? sender, RoutedEventArgs e)
    {
        RefreshClock();
        RefreshBatteries();
        if (_isExpanded) RefreshScreenTime();
        if (_config.ShowMiniPlayer) RefreshMedia();
    }

    private void PrevTrack_Click(object? sender, RoutedEventArgs e) => _sys.MediaCommand("previous");
    private void PlayPause_Click(object? sender, RoutedEventArgs e) => _sys.MediaCommand("play-pause");
    private void NextTrack_Click(object? sender, RoutedEventArgs e) => _sys.MediaCommand("next");

    private void MenuLock_Click(object? sender, RoutedEventArgs e)
    {
        _config.IsLocked = !_config.IsLocked;
        MenuLockItem.Header = _config.IsLocked ? "Открепить позицию" : "Закрепить позицию";
        LinuxStorage.SaveConfig(_config);
    }

    private void MenuMiniPlayer_Click(object? sender, RoutedEventArgs e)
    {
        _config.ShowMiniPlayer = !_config.ShowMiniPlayer;
        ApplyScaleAndMiniPlayer(save: true);
        if (_config.ShowMiniPlayer) RefreshMedia();
    }

    private void MenuScale_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && double.TryParse(item.Tag?.ToString(), CultureInfo.InvariantCulture, out var s))
        {
            _config.Scale = s;
            ApplyScaleAndMiniPlayer(save: true);
        }
    }

    private void MenuTheme_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && item.Tag is string themeId)
        {
            ApplyTheme(themeId, save: true);
        }
    }

    private void MenuExit_Click(object? sender, RoutedEventArgs e) => Close();

    private void ApplyScaleAndMiniPlayer(bool save)
    {
        double scale = Math.Clamp(_config.Scale, 0.75, 1.5);
        ScaleHost.LayoutTransform = new ScaleTransform(scale, scale);
        MiniPlayerSection.IsVisible = _config.ShowMiniPlayer;
        double h = _config.ShowMiniPlayer ? BaseHeight + MiniPlayerHeight : BaseHeight;
        RootCard.Height = h;
        Height = h * scale;
        Width = (_isExpanded ? ExpandedWidth : CollapsedWidth) * scale;
        if (save) LinuxStorage.SaveConfig(_config);
    }

    private void ApplyTheme(string themeId, bool save)
    {
        _config.Theme = themeId;
        (string bg, string border, double radius, string accent) = themeId switch
        {
            "macos" => ("#941E1E24", "#48FFFFFF", 22, "#30D158"),
            "win11" => ("#AC202024", "#38FFFFFF", 12, "#0078D4"),
            "nothing" => ("#CD0A0A0C", "#40FFFFFF", 24, "#FF2A2A"),
            "linux-ubuntu" => ("#942C001E", "#40E95420", 18, "#E95420"),
            "linux-fedora" => ("#941C2434", "#4051A2DA", 16, "#51A2DA"),
            "linux-debian" => ("#941C1920", "#40D70A53", 16, "#D70A53"),
            "linux-cachyos" => ("#94181C2A", "#4400BFA5", 16, "#00D4AA"),
            _ => ("#7818171A", "#33FFFFFF", 28, "#00D866")
        };

        RootCard.Background = Brush.Parse(bg);
        RootCard.BorderBrush = Brush.Parse(border);
        RootCard.CornerRadius = new CornerRadius(radius);
        var accentBrush = Brush.Parse(accent);
        LaptopArc.Stroke = accentBrush;
        PhoneArc.Stroke = accentBrush;
        HeadphonesArc.Stroke = accentBrush;

        if (save) LinuxStorage.SaveConfig(_config);
    }
}
