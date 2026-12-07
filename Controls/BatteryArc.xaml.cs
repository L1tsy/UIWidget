using System.Windows;
using System.Windows.Media;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace OneUIWidget.Controls;

public partial class BatteryArc : WpfUserControl
{
    private WpfColor _accentColor = WpfColor.FromRgb(0, 216, 102);
    private int? _lastPercent;
    private bool _lastCharging;

    public BatteryArc()
    {
        InitializeComponent();
        TrackPath.Data = BuildArcGeometry(27, 27, 22, 135, 270);
        UpdateValue(null, false);
    }

    public void SetAccentColor(WpfColor color)
    {
        _accentColor = color;
        UpdateValue(_lastPercent, _lastCharging);
    }

    public string IconData
    {
        set => IconPath.Data = Geometry.Parse(value);
    }

    public void UpdateValue(int? percent, bool isCharging)
    {
        _lastPercent = percent;
        _lastCharging = isCharging;
        if (!percent.HasValue)
        {
            FillPath.Data = null;
            PercentText.Text = "--";
            PercentText.Foreground = new SolidColorBrush(WpfColor.FromArgb(140, 255, 255, 255));
            IconPath.Opacity = 0.45;
            return;
        }

        int pct = Math.Clamp(percent.Value, 0, 100);
        double sweep = 270.0 * (pct / 100.0);

        FillPath.Data = sweep > 1 ? BuildArcGeometry(27, 27, 22, 135, sweep) : null;
        FillPath.Stroke = GetArcBrush(pct, isCharging);
        PercentText.Text = isCharging ? $"{pct}%⚡" : $"{pct}";
        PercentText.Foreground = new SolidColorBrush(WpfColor.FromArgb(245, 255, 255, 255));
        IconPath.Opacity = 1.0;
    }

    private WpfBrush GetArcBrush(int pct, bool isCharging)
    {
        if (isCharging)
            return new SolidColorBrush(_accentColor);
        if (pct <= 15)
            return new SolidColorBrush(WpfColor.FromRgb(255, 82, 82));
        if (pct <= 30)
            return new SolidColorBrush(WpfColor.FromRgb(255, 179, 0));
        return new SolidColorBrush(_accentColor);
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
}
