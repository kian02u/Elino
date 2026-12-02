using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Elino.Desktop.Controls;

public sealed record ChartPoint(DateTimeOffset Timestamp, long DownloadBps, long UploadBps);

/// <summary>
/// High-performance vector traffic rate chart supporting SplitArea (Sniffnet-inspired
/// dual download-up / upload-down baseline), StackedLine, and Bars styles.
/// </summary>
public sealed class TrafficChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartPoint>?> PointsProperty =
        AvaloniaProperty.Register<TrafficChartControl, IReadOnlyList<ChartPoint>?>(nameof(Points));

    public static readonly StyledProperty<string> ChartStyleProperty =
        AvaloniaProperty.Register<TrafficChartControl, string>(nameof(ChartStyle), "SplitArea");

    public static readonly StyledProperty<IBrush> DownloadBrushProperty =
        AvaloniaProperty.Register<TrafficChartControl, IBrush>(nameof(DownloadBrush), new SolidColorBrush(Color.Parse("#00E5B0")));

    public static readonly StyledProperty<IBrush> UploadBrushProperty =
        AvaloniaProperty.Register<TrafficChartControl, IBrush>(nameof(UploadBrush), new SolidColorBrush(Color.Parse("#6366F1")));

    public static readonly StyledProperty<IBrush> GridBrushProperty =
        AvaloniaProperty.Register<TrafficChartControl, IBrush>(nameof(GridBrush), new SolidColorBrush(Color.Parse("#23324D")));

    public static readonly StyledProperty<IBrush> LabelBrushProperty =
        AvaloniaProperty.Register<TrafficChartControl, IBrush>(nameof(LabelBrush), new SolidColorBrush(Color.Parse("#94A3B8")));

    static TrafficChartControl()
    {
        AffectsRender<TrafficChartControl>(PointsProperty, ChartStyleProperty, DownloadBrushProperty, UploadBrushProperty, GridBrushProperty, LabelBrushProperty);
    }

    public IReadOnlyList<ChartPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public string ChartStyle
    {
        get => GetValue(ChartStyleProperty);
        set => SetValue(ChartStyleProperty, value);
    }

    public IBrush DownloadBrush
    {
        get => GetValue(DownloadBrushProperty);
        set => SetValue(DownloadBrushProperty, value);
    }

    public IBrush UploadBrush
    {
        get => GetValue(UploadBrushProperty);
        set => SetValue(UploadBrushProperty, value);
    }

    public IBrush GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush LabelBrush
    {
        get => GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = Bounds;
        if (bounds.Width < 60 || bounds.Height < 40) return;

        const double leftPad = 62;
        const double rightPad = 14;
        const double topPad = 14;
        const double bottomPad = 24;

        var plot = new Rect(leftPad, topPad, bounds.Width - leftPad - rightPad, bounds.Height - topPad - bottomPad);
        var pts = Points;
        var style = ChartStyle ?? "SplitArea";
        var isSplit = string.Equals(style, "SplitArea", StringComparison.OrdinalIgnoreCase);

        var maxDown = pts is { Count: > 0 } ? Math.Max(1024L, pts.Max(p => p.DownloadBps)) : 1024L;
        var maxUp = pts is { Count: > 0 } ? Math.Max(1024L, pts.Max(p => p.UploadBps)) : 1024L;
        var maxVal = Math.Max(maxDown, maxUp);
        // Round up to nice human increment
        var scaleMax = (long)(maxVal * 1.15);

        var gridPen = new Pen(GridBrush, 1, new DashStyle([3, 4], 0));
        var basePen = new Pen(GridBrush, 1.2);
        var typeface = new Typeface("Inter, Segoe UI, sans-serif");

        if (isSplit)
        {
            var midY = plot.Top + plot.Height / 2.0;
            context.DrawLine(basePen, new Point(plot.Left, midY), new Point(plot.Right, midY));
            context.DrawLine(gridPen, new Point(plot.Left, plot.Top), new Point(plot.Right, plot.Top));
            context.DrawLine(gridPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));

            DrawAxisText(context, ByteFormatHelper.FormatSpeed(scaleMax), 4, plot.Top - 6, typeface, LabelBrush);
            DrawAxisText(context, "0 B/s", 4, midY - 7, typeface, LabelBrush);
            DrawAxisText(context, ByteFormatHelper.FormatSpeed(scaleMax), 4, plot.Bottom - 8, typeface, LabelBrush);

            if (pts is { Count: > 1 })
            {
                DrawAreaOrLine(context, pts, plot, midY, scaleMax, isUpper: true, DownloadBrush, fill: true);
                DrawAreaOrLine(context, pts, plot, midY, scaleMax, isUpper: false, UploadBrush, fill: true);
            }
        }
        else
        {
            for (var i = 0; i <= 3; i++)
            {
                var y = plot.Top + plot.Height * (i / 3.0);
                context.DrawLine(i == 3 ? basePen : gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var val = (long)(scaleMax * (1.0 - i / 3.0));
                DrawAxisText(context, ByteFormatHelper.FormatSpeed(val), 4, y - 7, typeface, LabelBrush);
            }

            if (pts is { Count: > 1 })
            {
                if (string.Equals(style, "Bars", StringComparison.OrdinalIgnoreCase))
                {
                    DrawBars(context, pts, plot, scaleMax, DownloadBrush, UploadBrush);
                }
                else
                {
                    DrawFlatSeries(context, pts, plot, scaleMax, isDownload: true, DownloadBrush);
                    DrawFlatSeries(context, pts, plot, scaleMax, isDownload: false, UploadBrush);
                }
            }
        }

        // Time labels
        if (pts is { Count: > 1 })
        {
            DrawAxisText(context, pts[0].Timestamp.ToLocalTime().ToString("HH:mm:ss"), plot.Left, plot.Bottom + 5, typeface, LabelBrush);
            DrawAxisText(context, pts[^1].Timestamp.ToLocalTime().ToString("HH:mm:ss"), plot.Right - 48, plot.Bottom + 5, typeface, LabelBrush);
        }
    }

    private static void DrawAreaOrLine(
        DrawingContext ctx,
        IReadOnlyList<ChartPoint> pts,
        Rect plot,
        double baselineY,
        long scaleMax,
        bool isUpper,
        IBrush brush,
        bool fill)
    {
        var halfH = plot.Height / 2.0;
        var strokeGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();

        using (var sCtx = strokeGeo.Open())
        using (var fCtx = fillGeo.Open())
        {
            for (var i = 0; i < pts.Count; i++)
            {
                var x = plot.Left + (plot.Width * i / Math.Max(1, pts.Count - 1));
                var val = isUpper ? pts[i].DownloadBps : pts[i].UploadBps;
                var ratio = Math.Clamp((double)val / scaleMax, 0, 1);
                var y = isUpper ? baselineY - ratio * halfH : baselineY + ratio * halfH;

                var p = new Point(x, y);
                if (i == 0)
                {
                    sCtx.BeginFigure(p, isFilled: false);
                    fCtx.BeginFigure(new Point(x, baselineY), isFilled: true);
                    fCtx.LineTo(p);
                }
                else
                {
                    sCtx.LineTo(p);
                    fCtx.LineTo(p);
                }

                if (i == pts.Count - 1)
                {
                    fCtx.LineTo(new Point(x, baselineY));
                }
            }
            fCtx.EndFigure(true);
            sCtx.EndFigure(false);
        }

        if (fill && brush is ISolidColorBrush sb)
        {
            var c = sb.Color;
            var grad = new LinearGradientBrush
            {
                StartPoint = isUpper ? new RelativePoint(0, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative),
                EndPoint = isUpper ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(0, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(110, c.R, c.G, c.B), 0),
                    new GradientStop(Color.FromArgb(16, c.R, c.G, c.B), 1)
                }
            };
            ctx.DrawGeometry(grad, null, fillGeo);
        }

        ctx.DrawGeometry(null, new Pen(brush, 2.0), strokeGeo);
    }

    private static void DrawFlatSeries(
        DrawingContext ctx,
        IReadOnlyList<ChartPoint> pts,
        Rect plot,
        long scaleMax,
        bool isDownload,
        IBrush brush)
    {
        var stroke = new StreamGeometry();
        using (var sCtx = stroke.Open())
        {
            for (var i = 0; i < pts.Count; i++)
            {
                var x = plot.Left + (plot.Width * i / Math.Max(1, pts.Count - 1));
                var val = isDownload ? pts[i].DownloadBps : pts[i].UploadBps;
                var ratio = Math.Clamp((double)val / scaleMax, 0, 1);
                var y = plot.Bottom - ratio * plot.Height;
                if (i == 0) sCtx.BeginFigure(new Point(x, y), false);
                else sCtx.LineTo(new Point(x, y));
            }
            sCtx.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(brush, 2.0), stroke);
    }

    private static void DrawBars(
        DrawingContext ctx,
        IReadOnlyList<ChartPoint> pts,
        Rect plot,
        long scaleMax,
        IBrush downBrush,
        IBrush upBrush)
    {
        var step = plot.Width / Math.Max(1, pts.Count);
        var barW = Math.Max(2, step * 0.36);

        for (var i = 0; i < pts.Count; i++)
        {
            var x = plot.Left + i * step;
            var downH = Math.Clamp((double)pts[i].DownloadBps / scaleMax, 0, 1) * plot.Height;
            var upH = Math.Clamp((double)pts[i].UploadBps / scaleMax, 0, 1) * plot.Height;

            if (downH > 0.5)
                ctx.FillRectangle(downBrush, new Rect(x, plot.Bottom - downH, barW, downH));
            if (upH > 0.5)
                ctx.FillRectangle(upBrush, new Rect(x + barW + 1, plot.Bottom - upH, barW, upH));
        }
    }

    private static void DrawAxisText(DrawingContext ctx, string text, double x, double y, Typeface typeface, IBrush brush)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, brush);
        ctx.DrawText(ft, new Point(x, y));
    }
}
