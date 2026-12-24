using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScopeDesk.Core;

namespace ScopeDesk;

public partial class MainWindow
{
    private readonly ObservableCollection<MeasurementEntry> measurements = [];
    private string? experimentPath;
    private bool experimentInitialized, experimentChanged;

    private sealed record MeasurementEntry(Measurement Item)
    {
        public string Name => Item.Name;
        public string Contents => string.Join(" · ", new[] { Item.Waves.Length > 0 ? $"{Item.Waves.Length} kanal" : "",
            Item.Screen != null ? "Ekran" : "", Item.Settings.Length > 0 ? "Ayarlar" : "" }.Where(part => part != ""));
        public string Time => (Item.WaveTime ?? Item.ScreenTime ?? Item.SettingsTime)?.ToLocalTime().ToString("g") ?? "—";
    }

    private (TextBox Box, string Source)[] LabelBoxes() =>
        [(LabelCh1, "CH1"), (LabelCh2, "CH2"), (LabelMath, "MATH"), (LabelRefA, "REFA"), (LabelRefB, "REFB")];

    private void InitExperiment()
    {
        MeasurementList.ItemsSource = measurements;
        experimentInitialized = true;
        UpdateExperimentStatus();
    }

    private void ExperimentEdited(object sender, TextChangedEventArgs e)
    {
        if (experimentInitialized) MarkExperimentChanged();
    }

    private void MarkExperimentChanged()
    {
        experimentChanged = true;
        UpdateExperimentStatus();
    }

    private void UpdateExperimentStatus()
    {
        ExperimentPath.Text = (experimentPath == null ? "Kaydedilmemiş oturum" : Path.GetFileName(experimentPath)) +
            (experimentChanged ? " · Kaydedilmemiş değişiklikler" : "");
        ExperimentPath.ToolTip = experimentPath ?? ExperimentPath.Text;
        Title = "KFKScope · TPS2012B" + (experimentChanged ? "  *" : "");
    }

    private bool AllowDiscardExperiment()
    {
        if (!experimentChanged) return true;
        var choice = MessageBox.Show(this, "Oturum değişiklikleri kaydedilsin mi?", "Deney oturumu",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.No) return true;
        if (choice != MessageBoxResult.Yes) return false;
        bool saved = false;
        Safe(() => saved = SaveExperiment());
        return saved;
    }

    private Experiment CurrentExperiment()
    {
        string title = ExperimentTitle.Text.Trim();
        if (title.Length == 0) throw new InvalidOperationException("Deney adı girin.");
        return new(title, ExperimentNotes.Text, measurements.Select(entry => entry.Item).ToArray());
    }

    private bool SaveExperiment()
    {
        var contents = CurrentExperiment();
        string? path = experimentPath ?? SavePath("KFKScope deney oturumu|*.kfkscope", Stamp("Deney", ".kfkscope"));
        if (path == null) return false;
        ExperimentFiles.Save(path, contents);
        experimentPath = path;
        experimentChanged = false;
        UpdateExperimentStatus();
        Status("Oturum kaydedildi · " + Path.GetFileName(path));
        return true;
    }

    private void SaveExperimentClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (Ready(false)) SaveExperiment();
    });

    private void NewExperimentClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false) || !AllowDiscardExperiment()) return;
        ReplaceExperiment(new("Yeni deney", "", []), null);
        Status("Yeni deney oturumu açıldı.");
    });

    private void OpenExperimentClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        string? path = OpenPath("KFKScope deney oturumu|*.kfkscope");
        if (path == null) return;
        var opened = ExperimentFiles.Read(path);
        if (!AllowDiscardExperiment()) return;
        ReplaceExperiment(opened, path);
        Status($"Oturum açıldı · {opened.Measurements.Length} ölçüm");
    });

    private void ReplaceExperiment(Experiment experiment, string? path)
    {
        experimentInitialized = false;
        try
        {
            experimentPath = path;
            ExperimentTitle.Text = experiment.Title;
            ExperimentNotes.Text = experiment.Notes;
            measurements.Clear();
            foreach (var item in experiment.Measurements) measurements.Add(new(item));
            MeasurementList.SelectedIndex = measurements.Count == 0 ? -1 : 0;
            if (measurements.Count == 0) RefreshMeasurementDraft(null);
            experimentChanged = false;
        }
        finally
        {
            experimentInitialized = true;
            UpdateExperimentStatus();
        }
    }

    private void EnsureMeasurementRoom()
    {
        if (measurements.Count >= ExperimentFiles.MaxMeasurements)
            throw new InvalidOperationException("Bu oturumda 100 ölçüm var. Yeni bir oturum açabilirsin.");
    }

    private Dictionary<string, string> ReadLabels(IReadOnlyDictionary<string, string> existing)
    {
        var labels = new Dictionary<string, string>(existing);
        foreach (var (box, source) in LabelBoxes())
        {
            string value = box.Text.Trim();
            if (value.Length == 0) labels.Remove(source);
            else labels[source] = value;
        }
        return labels;
    }

    private void AppendMeasurement(Measurement item)
    {
        var entry = new MeasurementEntry(item);
        measurements.Add(entry);
        MeasurementList.SelectedItem = entry;
        MeasurementList.ScrollIntoView(entry);
        MarkExperimentChanged();
    }

    private string DraftName() => string.IsNullOrWhiteSpace(MeasurementName.Text) ||
        MeasurementList.SelectedItem is MeasurementEntry { Name: var selected } && MeasurementName.Text.Trim() == selected
        ? "Ölçüm " + DateTime.Now.ToString("HH:mm:ss") : MeasurementName.Text.Trim();

    private void AddMeasurementClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        EnsureMeasurementRoom();
        var selectedWaves = IncludeWaves.IsChecked == true ? waves.ToArray() : [];
        byte[]? screen = IncludeScreen.IsChecked == true && image != null ? Imaging.PngBytes(image) : null;
        string commands = IncludeSetup.IsChecked == true ? setup : "";
        if (selectedWaves.Length == 0 && screen == null && commands.Length == 0)
            throw new InvalidOperationException("Önce dalga, ekran veya ayar verisi açıp ilgili kutuyu işaretle.");
        string notes = MeasurementNotes.Text.Length > 0 ? MeasurementNotes.Text : waveNote[..Math.Min(500, waveNote.Length)];
        Comparison? comparison = referenceWave != null && referenceTarget != null && selectedWaves.Any(wave =>
            wave.Source == referenceTarget && wave.XUnit == referenceWave.XUnit && wave.YUnit == referenceWave.YUnit)
            ? new(referenceWave, referenceTarget, referenceOffset) : null;
        AppendMeasurement(new(DraftName(), notes, selectedWaves, ReadLabels(waveLabels),
            selectedWaves.Length > 0 ? wavesCapturedAt : null, selectedWaves.Length > 0 ? waveOrigin : "",
            screen, screen == null ? "" : imageOrigin, screen == null ? null : imageCapturedAt,
            commands, commands.Length == 0 ? "" : setupIdentity, commands.Length == 0 ? "" : setupSource,
            commands.Length == 0 ? null : setupCapturedAt, pairedCapture && selectedWaves.Length > 1, screen == null ? "" : imageNote,
            comparison));
        Status("Açık veriler oturuma eklendi.");
    });

    private async void CaptureMeasurementClick(object sender, RoutedEventArgs e)
    {
        if (!Ready()) return;
        string[] sources = SelectedSources();
        if (sources.Length == 0) { Status("Dalga verileri sayfasından en az bir kanal seç."); return; }
        if (measurements.Count >= ExperimentFiles.MaxMeasurements) { Status("Oturumda 100 ölçüm var. Yeni bir oturum aç."); return; }
        StopLive();
        string name = DraftName(), notes = MeasurementNotes.Text;
        var labels = ReadLabels(new Dictionary<string, string>());
        bool ink = InkBox.IsChecked == true;
        string format = prefs.Compressed ? prefs.FastFormat : "BMP";
        await Run(demo ? "Demo ölçümü" : "Dalga, ekran ve ayar aktarımı", async ct =>
        {
            Measurement item;
            if (demo)
            {
                await Task.Delay(120, ct);
                item = new(name, notes, DemoWaves(sources).ToArray(), labels, null, "DEMO · sentetik dalgalar",
                    Imaging.PngBytes(Imaging.Demo(demoFrame)), "ÖRNEK KAYIT · " + Imaging.DemoTitle(demoFrame), null,
                    DemoSetup, "DEMO", "DEMO · sentetik ayarlar", null, true);
            }
            else
            {
                var device = session!;
                string identity = device.Identity;
                DateTimeOffset settingsTime = DateTimeOffset.Now;
                var result = await Task.Run(() => device.CaptureMeasurement(sources, ink, format, prefs.Timeout, ct), ct);
                SettingsCodec.Validate(result.Settings);
                item = new(name, notes, result.Waves.ToArray(), labels, result.CapturedAt, identity, result.Screen,
                    "TPS2012B · Tek çekim", result.CapturedAt, result.Settings, identity, "Cihazdan", settingsTime, true);
            }
            ct.ThrowIfCancellationRequested();
            DecodeScreen(item.Screen!);
            AppendMeasurement(item);
        });
    }

    private void ImportCompactFlashClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        EnsureMeasurementRoom();
        var dialog = new OpenFolderDialog { Title = "CompactFlash üzerindeki ALLnnnn klasörünü seç" };
        if (dialog.ShowDialog(this) != true) return;
        var item = CompactFlash.Read(dialog.FolderName);
        if (item.Screen != null) DecodeScreen(item.Screen);
        AppendMeasurement(item);
        Status("CompactFlash ölçümü eklendi · " + item.Name);
    });

    private void MeasurementSelected(object sender, SelectionChangedEventArgs e) =>
        RefreshMeasurementDraft((MeasurementList.SelectedItem as MeasurementEntry)?.Item);

    private void RefreshMeasurementDraft(Measurement? item)
    {
        MeasurementName.Text = item?.Name ?? "";
        MeasurementNotes.Text = item?.Notes ?? "";
        foreach (var (box, source) in LabelBoxes()) box.Text = item?.Labels.GetValueOrDefault(source, "") ?? "";
        var details = item is null ? Array.Empty<string>() : Artifacts(item).ToArray();
        MeasurementDetails.Text = details.Length == 0 ? "Oturumda ölçüm yok." : string.Join("\n", details);
    }

    private static IEnumerable<string> Artifacts(Measurement item)
    {
        if (item.Waves.Length > 0) yield return "Dalga · " + Describe(item.WaveOrigin, item.WaveTime);
        if (item.Screen != null) yield return "Ekran · " + Describe(item.ScreenOrigin, item.ScreenTime);
        if (item.Settings.Length > 0) yield return "Ayarlar · " + Describe(item.SettingsOrigin, item.SettingsTime);
        if (item.Comparison is { } comparison)
            yield return "Referans · " + comparison.Reference.Source + " · " + comparison.Target + " · Δt " + PlotView.Engineering(comparison.OffsetSeconds, "s");
    }

    private MeasurementEntry SelectedMeasurement() => MeasurementList.SelectedItem as MeasurementEntry
        ?? throw new InvalidOperationException("Listeden bir ölçüm seçin.");

    private void UpdateMeasurementClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        var entry = SelectedMeasurement();
        string name = MeasurementName.Text.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Ölçüm adı girin.");
        var replacement = new MeasurementEntry(entry.Item with { Name = name, Notes = MeasurementNotes.Text, Labels = ReadLabels(entry.Item.Labels) });
        measurements[measurements.IndexOf(entry)] = replacement;
        MeasurementList.SelectedItem = replacement;
        MarkExperimentChanged();
        Status("Ölçüm bilgileri güncellendi.");
    });

    private void RemoveMeasurementClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        var entry = SelectedMeasurement();
        int index = measurements.IndexOf(entry);
        measurements.RemoveAt(index);
        MeasurementList.SelectedIndex = Math.Min(index, measurements.Count - 1);
        MarkExperimentChanged();
        Status("Ölçüm oturumdan kaldırıldı.");
    });

    private void LoadMeasurementClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        LoadMeasurement(SelectedMeasurement().Item);
    });

    private void UseMeasurementReferenceClick(object sender, RoutedEventArgs e) => Safe(() =>
    {
        if (!Ready(false)) return;
        RequireWaves();
        StopLive();
        var item = SelectedMeasurement().Item;
        var choices = (from target in waves
                       from candidate in item.Waves
                       where target.XUnit == "s" && candidate.XUnit == "s" &&
                           target.YUnit == candidate.YUnit && target.YUnit != "?"
                       orderby target.Source != candidate.Source
                       select new ReferenceChoice(target.Source, candidate)).ToArray();
        if (choices.Length == 0) throw new InvalidOperationException("Açık dalga ve seçili ölçüm arasında birimleri eşleşen kanal yok.");
        var channels = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(ReferenceChoice.Label), SelectedIndex = 0 };
        var offset = new TextBox { Text = "0", MaxLength = 24 };
        var options = new StackPanel();
        AddField(options, "Açık dalga / oturum referansı", channels);
        AddField(options, "Zaman kaydırması (ms)", offset);
        OptionsWindow("Oturum referansı", options, "Karşılaştır", () =>
        {
            var choice = (ReferenceChoice)channels.SelectedItem;
            string demoLabel = choice.Wave.Instrument.StartsWith("DEMO", StringComparison.Ordinal) ? " · DEMO" : "";
            var wave = choice.Wave with { Source = item.Name + " · " + choice.Wave.Source + demoLabel };
            ApplyReference(wave, choice.Target, ReadOffset(offset.Text));
            SetPage(1);
            return true;
        }).ShowDialog();
    });

    private sealed record ReferenceChoice(string Target, Waveform Wave)
    {
        public string Label => Target + " / " + Wave.Source;
    }

    private void MeasurementDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(MeasurementList, element) is DataGridRow)
            LoadMeasurementClick(sender, e);
    }

    private void LoadMeasurement(Measurement item)
    {
        var frame = item.Screen == null ? null : DecodeScreen(item.Screen);
        StopLive();
        referenceWave = item.Comparison?.Reference;
        referenceTarget = item.Comparison?.Target;
        referenceOffset = item.Comparison?.OffsetSeconds ?? 0;
        DisplayWaves(item.Waves.ToList(), item.WaveOrigin, item.WaveTime, item.Labels, paired: item.Paired, note: item.Notes);
        if (frame == null)
        {
            image = null;
            imageOrigin = "";
            imageCapturedAt = null;
            CaptureImage.Source = null;
            EmptyScreen.Visibility = Visibility.Visible;
            FrameInfo.Text = "Görüntü bekleniyor";
        }
        else SetImage(frame, item.ScreenOrigin, item.ScreenTime);
        NoteBox.Text = item.ScreenNote;
        UpdatePopout();
        setupIdentity = item.Device;
        DisplaySetup(item.Settings, item.Settings.Length == 0 ? "Bu kayıtta ayar yok." : item.SettingsOrigin, item.SettingsTime);
        SetPage(item.Waves.Length > 0 ? 1 : frame != null ? 0 : 2);
        Status("Ölçüm açıldı · " + item.Name);
    }

    private static BitmapSource DecodeScreen(byte[] bytes)
    {
        var frame = Imaging.Decode(bytes);
        if (frame.PixelWidth > 10000 || frame.PixelHeight > 10000)
            throw new InvalidDataException("Ekran görüntüsünün boyutu çok büyük.");
        return frame;
    }

    private void SelectedReportClick(object sender, RoutedEventArgs e) => Safe(() => ExportReport(true));
    private void ExperimentReportClick(object sender, RoutedEventArgs e) => Safe(() => ExportReport(false));

    private void ExportReport(bool selectedOnly)
    {
        if (!Ready(false)) return;
        var experiment = CurrentExperiment();
        if (selectedOnly) experiment = experiment with { Measurements = [SelectedMeasurement().Item] };
        if (experiment.Measurements.Length == 0) throw new InvalidOperationException("Önce oturuma bir ölçüm ekleyin.");
        string? path = SavePath("Yazdırılabilir HTML raporu|*.html", Stamp("Deney_Raporu", ".html"));
        if (path == null) return;
        WriteReport(path, experiment);
        Status("HTML raporu kaydedildi · " + Path.GetFileName(path));
    }

    private static void WriteReport(string path, Experiment experiment)
    {
        static string E(string value) => WebUtility.HtmlEncode(value);
        var html = new StringBuilder("""
            <!doctype html><html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <style>
            html{color:#111;font:15px/1.5 system-ui,sans-serif}body{max-width:920px;margin:40px auto;padding:0 22px}
            h1,h2,h3{color:black}h2{border-bottom:1px solid #aaa;padding-bottom:.4rem}p{white-space:pre-wrap}
            img{display:block;width:auto;max-width:100%;height:auto}table{width:100%;border-collapse:collapse;margin:12px 0}
            th,td{border:1px solid #bbb;padding:.35rem .55rem;text-align:left}figure{margin:12px 0}
            figcaption{margin-top:4px}figure,table{break-inside:avoid}.source{font-size:.88em;color:#444}
            @media print{body{margin:0;padding:0}section+section{break-before:page}h2,h3{break-after:avoid}}
            </style>
            """);
        html.Append("<title>").Append(E(experiment.Title)).Append("</title></head><body><h1>").Append(E(experiment.Title)).Append("</h1>");
        if (experiment.Notes.Length > 0) html.Append("<p>").Append(E(experiment.Notes)).Append("</p>");
        foreach (var item in experiment.Measurements)
        {
            html.Append("<section><h2>").Append(E(item.Name)).Append("</h2>");
            if (item.Notes.Length > 0) html.Append("<p>").Append(E(item.Notes)).Append("</p>");
            html.Append("<p class=\"source\">").Append(E(string.Join("\n", Artifacts(item)))).Append("</p>");
            if (item.Screen != null)
            {
                byte[] screenshot = Imaging.PngBytes(DecodeScreen(item.Screen));
                AddImage(html, screenshot, "Osiloskop ekranı", item.ScreenNote);
            }
            if (item.Waves.Length > 0)
            {
                var plot = new PlotView { PrintTheme = true };
                plot.SetWaves(item.Waves, item.Labels, true);
                if (item.Comparison is { } comparison) plot.SetReference(comparison.Reference, comparison.Target, comparison.OffsetSeconds);
                var size = new Size(900, Math.Max(180, item.Waves.Length * 155));
                plot.Measure(size);
                plot.Arrange(new Rect(size));
                AddImage(html, Imaging.PngBytes(Imaging.Render(plot, 2)), "Dalga grafiği", "");
                html.Append("<h3>Dalga ölçümleri</h3><p class=\"source\">Tam kayıt aralığı</p><table><thead><tr><th>Kanal</th><th>Vpp / ΔY</th><th>RMS</th><th>Frekans</th><th>Görev oranı</th></tr></thead><tbody>");
                foreach (var wave in item.Waves)
                {
                    var row = Analyze(wave, item.Labels, wave.X[0], wave.X[^1]);
                    html.Append("<tr>");
                    foreach (string cell in new[] { row.Channel, row.PeakToPeak, row.Rms, row.Frequency, row.DutyCycle })
                        html.Append("<td>").Append(E(cell)).Append("</td>");
                    html.Append("</tr>");
                }
                html.Append("</tbody></table>");
                if (item.Comparison is { } overlay && item.Waves.FirstOrDefault(w => w.Source == overlay.Target) is { } target &&
                    WaveAnalysis.Compare(target, overlay.Reference, overlay.OffsetSeconds, target.X[0], target.X[^1]) is { } difference)
                    html.Append("<p>Referans farkı · ").Append(E("tepe " + DisplayMetric(difference.Peak, target.YUnit) +
                        " · RMS " + DisplayMetric(difference.Rms, target.YUnit) + $" · {difference.Count} örnek")).Append("</p>");
                var ch1 = item.Waves.FirstOrDefault(wave => wave.Source == "CH1");
                var ch2 = item.Waves.FirstOrDefault(wave => wave.Source == "CH2");
                if (item.Paired && ch1 is not null && ch2 is not null)
                    html.Append("<p>CH2 − CH1, ilk %50 yükselen kenar ").Append(E(DisplayMetric(
                        WaveAnalysis.Delay(ch1, ch2, double.NegativeInfinity, double.PositiveInfinity), "s"))).Append("</p>");
            }
            html.Append("</section>");
        }
        File.WriteAllText(path, html.Append("</body></html>").ToString(), Encoding.UTF8);
    }

    private static void AddImage(StringBuilder html, byte[] png, string caption, string note)
    {
        html.Append("<figure><img alt=\"").Append(WebUtility.HtmlEncode(caption)).Append("\" src=\"data:image/png;base64,")
            .Append(Convert.ToBase64String(png)).Append("\"><figcaption>").Append(WebUtility.HtmlEncode(caption)).Append("</figcaption>");
        if (note.Length > 0) html.Append("<p>").Append(WebUtility.HtmlEncode(note)).Append("</p>");
        html.Append("</figure>");
    }

    private async Task SelfTestExperiment(string folder)
    {
        SetPage(5);
        ExperimentTitle.Text = "PWM doğrulama";
        ExperimentNotes.Text = "Demo dalgaları ve tarihi ekran görüntüleri.";
        MeasurementName.Text = "İlk kayıt";
        MeasurementNotes.Text = "Açıklama <işaret>";
        LabelCh1.Text = "PWM girişi";
        ApplyReference(waves[0] with { Source = "Demo referansı · DEMO" }, "CH1", .00002);
        AddMeasurementClick(this, new RoutedEventArgs());
        if (measurements.Count != 1 || measurements[0].Item.Comparison is null) throw new Exception("Add measurement");
        MeasurementName.Text = "Tek çekim";
        CaptureMeasurementClick(this, new RoutedEventArgs());
        await Task.Delay(450);
        if (measurements.Count != 2 || busy) throw new Exception("Snapshot capture demo");
        var report = CurrentExperiment();
        string sessionFile = Path.Combine(folder, "demo-experiment.kfkscope");
        string reportPath = Path.Combine(folder, "demo-report.html");
        ExperimentFiles.Save(sessionFile, report);
        WriteReport(reportPath, report);
        string html = File.ReadAllText(reportPath);
        if (!html.Contains("Dalga ölçümleri") || !WebUtility.HtmlDecode(html).Contains("Açıklama <işaret>") ||
            html.Contains("<işaret>") || !html.Contains("Referans farkı"))
            throw new Exception("Printable experiment report");
        var reopened = ExperimentFiles.Read(sessionFile);
        ReplaceExperiment(reopened, sessionFile);
        UpdateLayout();
        await Task.Delay(100);
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-experiment.png"));
        LoadMeasurementClick(this, new RoutedEventArgs());
        if (waves.Count != 2 || waveLabels.GetValueOrDefault("CH1") != "PWM girişi" || referenceWave == null ||
            AnalysisGrid.Items.Count != 2 || image == null || setup != DemoSetup)
            throw new Exception("Experiment workspace reload");
        string csvPath = Path.Combine(folder, "demo-with-metadata.csv");
        WriteWaveExport(csvPath, WaveTable.Write(waves), waves);
        var (restored, meta) = WaveMetadata.Read(csvPath);
        if (restored.Count != 2 || !restored[0].Instrument.StartsWith("DEMO") || meta?.Labels?.GetValueOrDefault("CH1") != "PWM girişi")
            throw new Exception("CSV metadata workspace reload");
        UpdateLayout();
        await Task.Delay(100);
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-analysis.png"));
        string cf = Path.Combine(folder, "ALL0001");
        Directory.CreateDirectory(cf);
        File.WriteAllText(Path.Combine(cf, "F0001CH1.CSV"),
            "Record Length,3,,0,0\nVertical Units,V,,0.001,1\nHorizontal Units,s,,0.002,0\n");
        File.WriteAllBytes(Path.Combine(cf, "F0001TEK.PNG"), Imaging.PngBytes(Imaging.Demo()));
        File.WriteAllText(Path.Combine(cf, "F0001TEK.SET"), DemoSetup);
        var imported = CompactFlash.Read(cf);
        LoadMeasurement(imported);
        if (waves.Count != 1 || waves[0].YUnit != "V" || image?.PixelWidth != 320 || setup.Length == 0)
            throw new Exception("CompactFlash workspace reload");
        var previewTask = PreviewLoop("CH1", 1);
        await Task.Delay(1500);
        var firstFrame = waves;
        await Task.Delay(1200);
        if (waveOrigin != "DEMO · önizleme" || ReferenceEquals(firstFrame, waves)) throw new Exception("Numeric preview refresh");
        StopPreview();
        await previewTask;
        if (busy || preview != null || !Connected) throw new Exception("Numeric preview clean stop");
        LoadMeasurement(reopened.Measurements[0]);
    }
}
