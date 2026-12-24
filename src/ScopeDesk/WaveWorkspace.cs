using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScopeDesk.Core;

namespace ScopeDesk;

public partial class MainWindow
{
    private Dictionary<string, string> waveLabels = [];
    private string waveOrigin = "";
    private string waveNote = "";
    private bool pairedCapture;
    private Waveform? referenceWave;
    private string? referenceTarget;
    private double referenceOffset;
    private CancellationTokenSource? preview;

    private (CheckBox Box, string Source)[] ChannelBoxes() =>
        [(Ch1, "CH1"), (Ch2, "CH2"), (MathChannel, "MATH"), (RefA, "REFA"), (RefB, "REFB")];

    private string[] SelectedSources() => ChannelBoxes().Where(channel => channel.Box.IsChecked == true)
        .Select(channel => channel.Source).ToArray();

    private void DisplayWaves(List<Waveform> values, string origin, DateTimeOffset? time,
        Dictionary<string, string>? labels = null, bool resetView = true, bool paired = false, string note = "")
    {
        waves = values;
        wavesCapturedAt = time;
        waveOrigin = origin;
        waveNote = note;
        waveLabels = labels ?? [];
        pairedCapture = paired;
        WaveInfo.Text = values.Count == 0 ? "Dalga kaydı bekleniyor" : Describe(origin, time);
        WaveInfo.ToolTip = note.Length == 0 ? WaveInfo.Text : WaveInfo.Text + "\n" + note;
        Plot.MinHeight = Math.Max(260, waves.Count * 164);
        Plot.SetWaves(waves, waveLabels, resetView);
        RefreshReference();
    }

    private static string Describe(string origin, DateTimeOffset? time) =>
        time is { } value ? origin + " · " + value.ToLocalTime().ToString("g") : origin;

    private void RefreshReference()
    {
        bool matches = waves.Any(wave => wave.Source == referenceTarget && wave.XUnit == "s" &&
            wave.YUnit == referenceWave?.YUnit && wave.YUnit != "?");
        Plot.SetReference(matches ? referenceWave : null, referenceTarget, referenceOffset);
        ReferenceButton.Content = matches ? "Referansı düzenle…" : "Referans…";
    }

    private void ApplyReference(Waveform reference, string target, double offset)
    {
        referenceWave = reference;
        referenceTarget = target;
        referenceOffset = offset;
        RefreshReference();
        AnalysisPanel.IsExpanded = true;
        Status("Referans grafiğe eklendi.");
    }

    private static double ReadOffset(string text)
    {
        if ((!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double milliseconds) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds)) ||
            !double.IsFinite(milliseconds) || Math.Abs(milliseconds) > 1e12)
            throw new InvalidDataException("Geçerli bir zaman kaydırması girin.");
        return milliseconds / 1000;
    }

    private sealed record AnalysisRow(string Channel, string PeakToPeak, string Rms, string Frequency, string DutyCycle);

    private static AnalysisRow Analyze(Waveform wave, IReadOnlyDictionary<string, string> labels, double start, double end)
    {
        var result = WaveAnalysis.Measure(wave, start, end);
        string label = labels.GetValueOrDefault(wave.Source, "");
        return new(string.IsNullOrWhiteSpace(label) ? wave.Source : wave.Source + " · " + label,
            DisplayMetric(result.PeakToPeak, wave.YUnit), DisplayMetric(result.Rms, wave.YUnit),
            DisplayMetric(result.Frequency, "Hz"),
            result.DutyCycle is double duty ? duty.ToString("0.##") + " %" : "—");
    }

    private static string DisplayMetric(double? value, string unit) =>
        value is double number ? PlotView.Engineering(number, unit) : "—";

    private void UpdateAnalysis(object? sender = null, EventArgs? e = null)
    {
        if (waves.Count == 0)
        {
            AnalysisGrid.ItemsSource = Array.Empty<AnalysisRow>();
            AnalysisSummary.Text = "Ölçmek için dalga verisi aç.";
            return;
        }
        AnalysisGrid.ItemsSource = waves.Select(wave =>
        {
            var (start, end) = Plot.MeasurementRange(wave.XUnit);
            return Analyze(wave, waveLabels, start, end);
        }).ToArray();
        List<string> details = [waves.Any(w => Plot.HasCursors(w.XUnit)) ? "A–B arası" : "Görünen aralık"];
        var ch1 = waves.Find(wave => wave.Source == "CH1");
        var ch2 = waves.Find(wave => wave.Source == "CH2");
        if (pairedCapture && ch1 is not null && ch2 is not null)
        {
            var (start, end) = Plot.MeasurementRange(ch1.XUnit);
            details.Add("CH2 − CH1, ilk %50 yükselen kenar " + DisplayMetric(WaveAnalysis.Delay(ch1, ch2, start, end), "s"));
        }
        if (referenceWave is { } reference && waves.Find(wave => wave.Source == referenceTarget) is { } target)
        {
            var (start, end) = Plot.MeasurementRange(target.XUnit);
            var difference = WaveAnalysis.Compare(target, reference, referenceOffset, start, end);
            details.Add(difference is null ? "Referans farkı için örtüşen, aynı birimde örnekler gerekir" :
                $"Referans farkı · tepe {DisplayMetric(difference.Peak, target.YUnit)} · RMS {DisplayMetric(difference.Rms, target.YUnit)} · {difference.Count} örnek");
        }
        AnalysisSummary.Text = string.Join("   •   ", details);
    }

    private async void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (preview != null)
        {
            StopPreview();
            Status(busy ? "Önizleme duruyor. Açık aktarım tamamlanacak." : "Dalga önizleme durdu.");
            return;
        }
        if (!Ready()) return;
        var channels = ChannelBoxes().Take(2).Where(channel => channel.Box.IsEnabled).Select(channel => channel.Source).ToArray();
        if (channels.Length == 0) { Status("Cihazda CH1 veya CH2'yi açıp kanalları yenile."); return; }
        string source = channels.FirstOrDefault(SelectedSources().Contains) ?? channels[0];
        var selection = new ComboBox { ItemsSource = channels, SelectedItem = source };
        var interval = new ComboBox { ItemsSource = new[] { 1, 2, 5, 10 }, SelectedIndex = 1 };
        var options = new StackPanel();
        AddField(options, "Kanal", selection);
        AddField(options, "Aktarımlar arası bekleme (s)", interval);
        options.Children.Add(new TextBlock { Text = "Son alınan dalga gösterilir. Yenilenme süresi cihaz ve seri bağlantıya bağlıdır.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 10) });
        if (OptionsWindow("Dalga önizleme", options, "Başlat", () => true).ShowDialog() != true) return;
        await PreviewLoop((string)selection.SelectedItem, (int)interval.SelectedItem);
    }

    private async Task PreviewLoop(string source, int interval)
    {
        if (!Ready()) return;
        StopLive();
        var loop = new CancellationTokenSource();
        preview = loop;
        UpdateConnection();
        CancelButton.Visibility = Visibility.Visible;
        bool received = false;
        try
        {
            while (!loop.IsCancellationRequested && Connected && !closing)
            {
                if (WindowState == WindowState.Minimized || busy)
                {
                    await Task.Delay(200, loop.Token);
                    continue;
                }
                bool success = await Run("Dalga önizleme · " + source, async ct =>
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    Waveform wave;
                    if (demo)
                    {
                        await Task.Delay(120, ct);
                        wave = DemoWaves([source], received ? DateTimeOffset.Now.Millisecond / 500.0 : 0).Single();
                    }
                    else
                    {
                        var device = session!;
                        wave = await Task.Run(() => device.PreviewWave(source, ct), ct);
                    }
                    if (loop.IsCancellationRequested) return;
                    string origin = demo ? "DEMO · önizleme" : "Cihaz önizlemesi";
                    DisplayWaves([wave], origin, DateTimeOffset.Now, waveLabels, !received);
                    WaveInfo.Text = $"{origin} · {DateTime.Now:HH:mm:ss} · {watch.Elapsed.TotalSeconds:0.0} s";
                    received = true;
                });
                if (!success || loop.IsCancellationRequested) break;
                await Task.Delay(TimeSpan.FromSeconds(interval), loop.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(preview, loop)) StopPreview();
            loop.Dispose();
        }
    }

    private void StopPreview()
    {
        var old = preview;
        preview = null;
        old?.Cancel();
        PreviewButton.Content = "Dalga önizle…";
        if (!busy && live == null) CancelButton.Visibility = Visibility.Collapsed;
    }

    private void ReferenceClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        StopLive();
        RequireWaves();
        var targets = new ComboBox { ItemsSource = waves.Where(w => w.XUnit == "s" && w.YUnit != "?").Select(w => w.Source).ToArray() };
        if (targets.Items.Count == 0) throw new InvalidOperationException("Referans için zaman ekseni saniye ve dikey birimi bilinen bir kanal gerekir.");
        targets.SelectedItem = referenceTarget;
        if (targets.SelectedIndex < 0) targets.SelectedIndex = 0;
        var offset = new TextBox { Text = (referenceOffset * 1000).ToString("G12"), MaxLength = 24 };
        var path = new TextBox { IsReadOnly = true, Text = referenceWave?.Source ?? "" };
        string? selectedFile = null;
        var open = new Button { Content = "Dosya seç…" };
        open.Click += (_, _) =>
        {
            string? selected = OpenPath("Dalga ve simülasyon verileri|*.csv;*.txt;*.tsv");
            if (selected == null) return;
            selectedFile = selected;
            path.Text = Path.GetFileName(selected);
        };
        var line = new DockPanel();
        DockPanel.SetDock(open, Dock.Right);
        line.Children.Add(open);
        line.Children.Add(path);
        var mode = new ComboBox { ItemsSource = new[] { "KFKScope / Tektronix", "Sütun seç (MATLAB / LTspice / CSV)" }, SelectedIndex = 0 };
        var column = new TextBox { Text = "1", MaxLength = 4 };
        var values = new TextBox { Text = "2", MaxLength = 4 };
        var units = new ComboBox { ItemsSource = new[] { "V", "mV", "A", "mA" }, SelectedIndex = 0 };
        var timeUnits = new ComboBox { ItemsSource = new[] { "s", "ms", "µs", "ns" }, SelectedIndex = 0 };
        var knownChannel = new ComboBox { ItemsSource = new[] { "Hedefle aynı kanal (veya tek kanal)", "CH1", "CH2", "MATH", "REFA", "REFB" }, SelectedIndex = 0 };
        var fields = new StackPanel { Visibility = Visibility.Collapsed };
        var known = new StackPanel();
        var panel = new StackPanel();
        AddField(panel, "Hedef kanal", targets);
        AddField(panel, "Referans kaydı", line);
        AddField(panel, "Dosya biçimi", mode);
        AddField(known, "Referans kanalı", knownChannel);
        AddField(fields, "Zaman sütunu / birimi", Pair(column, timeUnits));
        AddField(fields, "Değer sütunu / birimi", Pair(values, units));
        panel.Children.Add(known);
        panel.Children.Add(fields);
        AddField(panel, "Zaman kaydırması (ms) · pozitif değer sağa taşır", offset);
        mode.SelectionChanged += (_, _) =>
        {
            fields.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            known.Visibility = mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        Window dialog = OptionsWindow("Referans karşılaştırması", panel, "Uygula", () =>
        {
            string key = targets.SelectedItem as string ?? throw new InvalidDataException("Bir hedef kanal seçin.");
            var target = waves.Single(w => w.Source == key);
            double offsetSeconds = ReadOffset(offset.Text);
            Waveform? result = referenceWave;
            if (selectedFile != null && mode.SelectedIndex == 0)
            {
                var (candidates, _) = WaveMetadata.Read(selectedFile);
                string requested = knownChannel.SelectedIndex == 0 ? key : knownChannel.SelectedItem as string ?? key;
                result = candidates.Find(wave => wave.Source == requested);
                if (result == null && knownChannel.SelectedIndex == 0 && candidates.Count == 1) result = candidates[0];
                if (result == null) throw new InvalidDataException("Bu dosyada seçilen referans kanalı yok.");
                result = result with { Source = Path.GetFileName(selectedFile) + " · " + result.Source +
                    (result.Instrument.StartsWith("DEMO", StringComparison.Ordinal) ? " · DEMO" : "") };
            }
            else if (selectedFile != null)
            {
                if (!int.TryParse(column.Text, out int timeColumn) || !int.TryParse(values.Text, out int valueColumn))
                    throw new InvalidDataException("Sütun numaraları 1'den başlar.");
                result = ReferenceTable.ReadFile(selectedFile, timeColumn, valueColumn, (string)timeUnits.SelectedItem,
                    (string)units.SelectedItem);
            }
            if (result is null) throw new InvalidDataException("Bir referans dosyası seçin.");
            if (target.XUnit != result.XUnit || target.YUnit != result.YUnit)
                throw new InvalidDataException($"Hedef birimleri {target.XUnit}/{target.YUnit}; referans birimleri {result.XUnit}/{result.YUnit}.");
            ApplyReference(result, key, offsetSeconds);
            return true;
        });
        if (referenceWave != null)
        {
            var clear = new Button { Content = "Referansı kaldır", HorizontalAlignment = HorizontalAlignment.Left };
            clear.Click += (_, _) => { referenceWave = null; RefreshReference(); dialog.Close(); };
            panel.Children.Add(clear);
        }
        dialog.ShowDialog();
    });

    private static DockPanel Pair(Control first, Control second)
    {
        var pair = new DockPanel();
        second.Width = 130;
        DockPanel.SetDock(second, Dock.Right);
        pair.Children.Add(second);
        pair.Children.Add(first);
        return pair;
    }

    private static void AddField(StackPanel panel, string label, FrameworkElement input)
    {
        panel.Children.Add(new TextBlock { Text = label, Foreground = Theme.Brush("Muted"), Margin = new(0, 0, 0, 4) });
        input.Margin = new(0, 0, 0, 10);
        panel.Children.Add(input);
    }

    private Window OptionsWindow(string title, StackPanel panel, string action, Func<bool> accept)
    {
        var root = new DockPanel { Margin = new(18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Vazgeç", IsCancel = true };
        var ok = new Button { Content = action, IsDefault = true, Style = (Style)FindResource("Primary") };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var message = new TextBlock { Foreground = Theme.Brush("Danger"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
        DockPanel.SetDock(message, Dock.Bottom);
        root.Children.Add(message);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var window = new Window
        {
            Owner = this, Title = title, Width = 460, SizeToContent = SizeToContent.Height, MaxHeight = 650,
            Background = Theme.Brush("Canvas"), Foreground = Theme.Brush("Ink"), Content = root, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        ok.Click += (_, _) =>
        {
            try { if (accept()) window.DialogResult = true; }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        return window;
    }
}
