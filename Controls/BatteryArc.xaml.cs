using System.Windows;
using System.Windows.Media;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace OneUIWidget.Controls;

public partial class BatteryArc : WpfUserControl
{
    private WpfColor _accentColor = WpfColor.FromRgb(0, 216, 102);
    private bool _closedRing;
    private bool _dotted;
    private double _strokeThickness = 5.5;
    private int? _lastPercent = -999;
    private bool _lastCharging;
    private bool _forceRedraw = true;

    public BatteryArc()
    {
        InitializeComponent();
        RebuildTrack();
        UpdateValue(null, false);
    }

    public void SetThemeStyle(WpfColor color, bool closedRing, bool dotted, double thickness, WpfFontFamily font)
    {
        _accentColor = color;
        _closedRing = closedRing;
        _dotted = dotted;
        _strokeThickness = thickness;
        PercentText.FontFamily = font;

        TrackPath.StrokeThickness = thickness;
        FillPath.StrokeThickness = thickness;

        if (dotted)
        {
            var dash = new DoubleCollection { 1.0, 1.6 };
            TrackPath.StrokeDashArray = dash;
            FillPath.StrokeDashArray = dash;
            TrackPath.StrokeStartLineCap = PenLineCap.Flat;
            TrackPath.StrokeEndLineCap = PenLineCap.Flat;
            FillPath.StrokeStartLineCap = PenLineCap.Flat;
            FillPath.StrokeEndLineCap = PenLineCap.Flat;
        }
        else
        {
            TrackPath.StrokeDashArray = null;
            FillPath.StrokeDashArray = null;
            TrackPath.StrokeStartLineCap = PenLineCap.Round;
            TrackPath.StrokeEndLineCap = PenLineCap.Round;
            FillPath.StrokeStartLineCap = PenLineCap.Round;
            FillPath.StrokeEndLineCap = PenLineCap.Round;
        }

        RebuildTrack();
        _forceRedraw = true;
        UpdateValue(_lastPercent == -999 ? null : _lastPercent, _lastCharging);
    }

    private void RebuildTrack()
    {
        double start = _closedRing ? -90 : 135;
        double sweep = _closedRing ? 359.5 : 270;
        TrackPath.Data = BuildArcGeometry(27, 27, 22, start, sweep);
    }

    public string IconData
    {
        set => IconPath.Data = Geometry.Parse(value);
    }

    public void UpdateValue(int? percent, bool isCharging)
    {
        if (!_forceRedraw && percent == _lastPercent && isCharging == _lastCharging)
            return;

        _forceRedraw = false;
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
        double maxSweep = _closedRing ? 359.5 : 270.0;
        double start = _closedRing ? -90.0 : 135.0;
        double sweep = maxSweep * (pct / 100.0);

        FillPath.Data = sweep > 1 ? BuildArcGeometry(27, 27, 22, start, sweep) : null;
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
