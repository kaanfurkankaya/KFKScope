using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScopeDesk.Core;

namespace ScopeDesk;

public sealed class PlotView : FrameworkElement
{
    private const double Left = 76;
    private const double Right = 22;
    private IReadOnlyList<Waveform> waves = [];
    private IReadOnlyDictionary<string, string> labels = new Dictionary<string, string>();
    private (string Unit, double Time)? a, b;
    private double zoom = 1, center = .5;
    private Waveform? reference;
    private string? referenceTarget;
    private double referenceOffset;
    private static readonly Brush[] DarkColors = [Brushes.Gold, Brushes.DeepSkyBlue, Brushes.MediumPurple, Brushes.LightGreen, Brushes.Orange];
    private static readonly Brush[] LightColors = [Brushes.DarkGoldenrod, Brushes.RoyalBlue, Brushes.DarkMagenta, Brushes.DarkGreen, Brushes.DarkRed];
    public bool PrintTheme { get; init; }
    public event EventHandler? RangeChanged;

    public PlotView()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        MouseWheel += (_, e) =>
        {
            double anchor = MouseFraction(e.GetPosition(this).X);
            double point = center - .5 / zoom + anchor / zoom;
            zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.5 : 1 / 1.5), 1, 64);
            center = Math.Clamp(point + (.5 - anchor) / zoom, .5 / zoom, 1 - .5 / zoom);
            Changed();
            e.Handled = true;
        };
        MouseDown += (_, e) =>
        {
            if (waves.Count == 0) return;
            if (e.ClickCount == 2) { Reset(); return; }
            var mouse = e.GetPosition(this);
            var wave = waves[Math.Clamp((int)(mouse.Y * waves.Count / Math.Max(1, ActualHeight)), 0, waves.Count - 1)];
            var (start, end) = VisibleRange(wave.XUnit);
            var point = (wave.XUnit, start + (end - start) * MouseFraction(mouse.X));
            if (e.ChangedButton == MouseButton.Left) a = point;
            if (e.ChangedButton == MouseButton.Right) b = point;
            Changed();
        };
    }

    private double PlotWidth => Math.Max(10, ActualWidth - Left - Right);
    private double MouseFraction(double x) => Math.Clamp((x - Left) / PlotWidth, 0, 1);

    public void SetWaves(IReadOnlyList<Waveform> value, IReadOnlyDictionary<string, string> names, bool reset)
    {
        waves = value;
        labels = names;
        if (reset) Reset();
        else Changed();
    }

    public void SetReference(Waveform? wave, string? target, double offset)
    {
        reference = wave;
        referenceTarget = target;
        referenceOffset = offset;
        Changed();
    }

    public void Reset() { zoom = 1; center = .5; a = b = null; Changed(); }

    private void Changed()
    {
        InvalidateVisual();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    public (double Start, double End) MeasurementRange(string unit)
    {
        if (a is { } first && b is { } second && first.Unit == unit && second.Unit == unit)
            return (Math.Min(first.Time, second.Time), Math.Max(first.Time, second.Time));
        return VisibleRange(unit);
    }

    public bool HasCursors(string unit) => a?.Unit == unit && b?.Unit == unit;

    private (double Start, double End) VisibleRange(string unit)
    {
        var group = waves.Where(wave => wave.XUnit == unit).ToArray();
        double start = group.Min(wave => wave.X[0]), end = group.Max(wave => wave.X[^1]);
        if (end == start) end = start + 1;
        double span = end - start;
        return (start + span * (center - .5 / zoom), end - span * (1 - center - .5 / zoom));
    }

    public static string Engineering(double value, string unit)
    {
        if (!double.IsFinite(value)) return "—";
        if (unit == "?") return value.ToString("G4", CultureInfo.CurrentCulture) + " ?";
        int power = value == 0 ? 0 : Math.Clamp((int)Math.Floor(Math.Log10(Math.Abs(value)) / 3) * 3, -12, 9);
        string prefix = power switch { -12 => "p", -9 => "n", -6 => "µ", -3 => "m", 3 => "k", 6 => "M", 9 => "G", _ => "" };
        return (value / Math.Pow(10, power)).ToString("G4", CultureInfo.CurrentCulture) + " " + prefix + unit;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        Brush background = PrintTheme ? Brushes.White : Theme.Brush("Surface");
        Brush muted = PrintTheme ? Brushes.DimGray : Theme.Brush("Muted");
        Brush accent = PrintTheme ? Brushes.DarkSlateGray : Theme.Brush("Mint");
        var grid = new Pen(PrintTheme ? Brushes.LightGray : Theme.Brush("Line"), 1);
        dc.DrawRectangle(background, null, new Rect(RenderSize));
        if (waves.Count == 0)
        {
            Text(dc, "Dalga verisi bekleniyor. Kanal seçip verileri al veya dosya aç.", 25, 24, muted, 14);
            return;
        }
        double lane = ActualHeight / waves.Count;
        for (int k = 0; k < waves.Count; k++)
        {
            var wave = waves[k];
            var overlaid = wave.Source == referenceTarget ? reference : null;
            double top = lane * k + 31, height = Math.Max(10, lane - 84), width = PlotWidth;
            var (xmin, xmax) = VisibleRange(wave.XUnit);
            double ymin = wave.Y.Min(), ymax = wave.Y.Max();
            if (overlaid != null)
            {
                ymin = Math.Min(ymin, overlaid.Y.Min());
                ymax = Math.Max(ymax, overlaid.Y.Max());
            }
            double pad = Math.Max((ymax - ymin) * .10, Math.Max(Math.Abs(ymin) * .01, 1e-12));
            ymin -= pad;
            ymax += pad;
            Brush color = (PrintTheme ? LightColors : DarkColors)[k % DarkColors.Length];
            string name = labels.TryGetValue(wave.Source, out string? label) && label.Length > 0 ? wave.Source + " · " + label : wave.Source;
            string demo = wave.Instrument.StartsWith("DEMO", StringComparison.Ordinal) ? " · DEMO" : "";
            string envelope = wave.Format == "ENV" ? " · Min/max zarf" : "";
            Text(dc, name + " · " + wave.X.Length + " örnek" + envelope + demo, Left, lane * k + 5, color, 12, width);
            for (int i = 0; i <= 10; i++)
            {
                double gx = Left + i * width / 10;
                dc.DrawLine(grid, new(gx, top), new(gx, top + height));
            }
            for (int i = 0; i <= 4; i++)
            {
                double gy = top + i * height / 4;
                dc.DrawLine(grid, new(Left, gy), new(Left + width, gy));
                Text(dc, Engineering(ymax - i * (ymax - ymin) / 4, wave.YUnit), 3, gy - 6, muted, 10, Left - 8);
            }
            Text(dc, Engineering(xmin, wave.XUnit), Left, top + height + 5, muted);
            Text(dc, Engineering((xmin + xmax) / 2, wave.XUnit), Left + width / 2 - 25, top + height + 5, muted);
            Text(dc, Engineering(xmax, wave.XUnit), Left + width - 59, top + height + 5, muted);
            dc.PushClip(new RectangleGeometry(new Rect(Left, top, width, height)));
            double Px(double x) => Left + (x - xmin) / (xmax - xmin) * width;
            double Py(double y) => top + (ymax - y) / (ymax - ymin) * height;
            DrawWave(dc, wave, 0, xmin, xmax, Px, Py, new Pen(color, 1.35));
            if (overlaid != null)
                DrawWave(dc, overlaid, referenceOffset, xmin, xmax, Px, Py, new Pen(accent, 1.35) { DashStyle = DashStyles.Dash });
            foreach (var (point, letter) in new[] { (a, "A"), (b, "B") })
            {
                if (point is not { } cursor || cursor.Unit != wave.XUnit) continue;
                double x = Px(cursor.Time);
                dc.DrawLine(new Pen(accent, 1) { DashStyle = DashStyles.Dot }, new(x, top), new(x, top + height));
                Text(dc, letter, x + 4, top + 3, accent);
            }
            dc.Pop();
            if (a is { } first && b is { } second && first.Unit == wave.XUnit && second.Unit == wave.XUnit)
            {
                double? delta = SampleAt(wave, second.Time) - SampleAt(wave, first.Time);
                Text(dc, "B − A  Δx " + Engineering(second.Time - first.Time, wave.XUnit) +
                    (delta.HasValue ? "   Δy " + Engineering(delta.Value, wave.YUnit) : ""), Left, top + height + 23, accent);
            }
            else if (overlaid != null)
                Text(dc, "Kesik çizgi · " + overlaid.Source, Left, top + height + 23, accent, 11, width);
        }
    }

    private static double? SampleAt(Waveform wave, double time)
    {
        if (wave.Format == "ENV" || time < wave.X[0] || time > wave.X[^1]) return null;
        int i = Array.BinarySearch(wave.X, time);
        if (i >= 0) return wave.Y[i];
        i = ~i;
        return time - wave.X[i - 1] <= wave.X[i] - time ? wave.Y[i - 1] : wave.Y[i];
    }

    private static void DrawWave(DrawingContext dc, Waveform wave, double offset, double xmin, double xmax,
        Func<double, double> px, Func<double, double> py, Pen pen)
    {
        var (start, end) = WaveAnalysis.Range(wave.X, xmin - offset, xmax - offset);
        if (wave.Format == "ENV")
        {
            for (int i = start + start % 2; i + 1 < end; i += 2)
            {
                double x = px(wave.X[i] + offset);
                dc.DrawLine(pen, new(x, py(wave.Y[i])), new(x, py(wave.Y[i + 1])));
            }
            return;
        }
        start = Math.Max(0, start - 1);
        end = Math.Min(wave.X.Length, end + 1);
        if (start >= end) return;
        if (end - start == 1)
        {
            dc.DrawEllipse(pen.Brush, null, new(px(wave.X[start] + offset), py(wave.Y[start])), 2, 2);
            return;
        }
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new(px(wave.X[start] + offset), py(wave.Y[start])), false, false);
            int bucket = Math.Max(1, (end - start) / 2200);
            for (int i = start + 1; i < end; i += bucket)
            {
                int low = i, high = i;
                for (int j = i + 1; j < Math.Min(i + bucket, end); j++)
                {
                    if (wave.Y[j] < wave.Y[low]) low = j;
                    if (wave.Y[j] > wave.Y[high]) high = j;
                }
                int first = Math.Min(low, high), last = Math.Max(low, high);
                path.LineTo(new(px(wave.X[first] + offset), py(wave.Y[first])), true, false);
                if (first != last) path.LineTo(new(px(wave.X[last] + offset), py(wave.Y[last])), true, false);
            }
            path.LineTo(new(px(wave.X[end - 1] + offset), py(wave.Y[end - 1])), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void Text(DrawingContext dc, string text, double x, double y, Brush color, double size = 11, double maxWidth = 1000)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = Math.Max(1, maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(formatted, new Point(x, y));
    }
}
