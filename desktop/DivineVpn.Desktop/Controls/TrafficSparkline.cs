using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DivineVpn.Desktop.Controls;

public sealed class TrafficSparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> DownloadSamplesProperty =
        AvaloniaProperty.Register<TrafficSparkline, IReadOnlyList<double>?>(nameof(DownloadSamples));

    public static readonly StyledProperty<IReadOnlyList<double>?> UploadSamplesProperty =
        AvaloniaProperty.Register<TrafficSparkline, IReadOnlyList<double>?>(nameof(UploadSamples));

    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<TrafficSparkline, int>(nameof(Revision));

    static TrafficSparkline()
    {
        AffectsRender<TrafficSparkline>(DownloadSamplesProperty, UploadSamplesProperty, RevisionProperty);
    }

    public IReadOnlyList<double>? DownloadSamples
    {
        get => GetValue(DownloadSamplesProperty);
        set => SetValue(DownloadSamplesProperty, value);
    }

    public IReadOnlyList<double>? UploadSamples
    {
        get => GetValue(UploadSamplesProperty);
        set => SetValue(UploadSamplesProperty, value);
    }

    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        // Subtle horizontal reference gridlines
        var gridPen = new Pen(new SolidColorBrush(Color.Parse("#E2E8F0")), 1);
        for (int i = 1; i <= 3; i++)
        {
            var y = h * (i / 4.0);
            context.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        }

        var down = DownloadSamples ?? Array.Empty<double>();
        var up = UploadSamples ?? Array.Empty<double>();

        double maxVal = 1024.0; // min 1 KB/s scale
        foreach (var v in down) if (v > maxVal) maxVal = v;
        foreach (var v in up) if (v > maxVal) maxVal = v;
        maxVal *= 1.15;

        DrawSeries(context, w, h, up, maxVal, Color.Parse("#0284C7"), fillAlpha: 22);
        DrawSeries(context, w, h, down, maxVal, Color.Parse("#059669"), fillAlpha: 34);
    }

    private static void DrawSeries(DrawingContext ctx, double w, double h, IReadOnlyList<double> samples, double maxVal, Color strokeColor, byte fillAlpha)
    {
        if (samples.Count < 2) return;

        var stepX = w / Math.Max(1, samples.Count - 1);
        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();

        using (var lc = lineGeo.Open())
        using (var fc = fillGeo.Open())
        {
            for (int i = 0; i < samples.Count; i++)
            {
                var x = i * stepX;
                var norm = Math.Clamp(samples[i] / maxVal, 0.0, 1.0);
                var y = h - 4 - norm * (h - 10);
                var pt = new Point(x, y);

                if (i == 0)
                {
                    lc.BeginFigure(pt, false);
                    fc.BeginFigure(new Point(x, h), true);
                    fc.LineTo(pt);
                }
                else
                {
                    lc.LineTo(pt);
                    fc.LineTo(pt);
                }

                if (i == samples.Count - 1)
                {
                    fc.LineTo(new Point(x, h));
                    fc.EndFigure(true);
                    lc.EndFigure(false);
                }
            }
        }

        var fillBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(fillAlpha, strokeColor.R, strokeColor.G, strokeColor.B), 0),
                new GradientStop(Color.FromArgb(0, strokeColor.R, strokeColor.G, strokeColor.B), 1)
            }
        };

        ctx.DrawGeometry(fillBrush, null, fillGeo);
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(strokeColor), 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), lineGeo);
    }
}
