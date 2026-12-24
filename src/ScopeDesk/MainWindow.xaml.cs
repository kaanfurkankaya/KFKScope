using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using ScopeDesk.Core;

namespace ScopeDesk;

public partial class MainWindow : Window
{
    private readonly Preferences prefs = Preferences.Load();
    private ScopeSession? session;
    private bool demo, busy, closing, selfTesting;
    private CancellationTokenSource? operation, live;
    private BitmapSource? image;
    private string imageOrigin = "";
    private DateTimeOffset? imageCapturedAt;
    private List<Waveform> waves = [];
    private string setup = "";
    private string setupIdentity = "Dosyadan";
    private string setupSource = "";
    private DateTimeOffset? setupCapturedAt;
    private DateTimeOffset? wavesCapturedAt;
    private string imageNote = "";
    private Window? popout;
    private Image? popoutImage;
    private TextBlock? popoutLabel;
    private int demoFrame;
    private readonly DispatcherTimer transferTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch transferWatch = new();
    private TransferProgress? transferProgress;
    private bool transferring;
    private bool captureIsDemo;
    private int captureSequence;
    private bool Connected => demo || session != null;

    public MainWindow()
    {
        InitializeComponent();
        Plot.RangeChanged += UpdateAnalysis;
        InitExperiment();
        transferTimer.Tick += (_, _) => RefreshTransferDetails();
        BaudBox.ItemsSource = new[] { 300, 600, 1200, 2400, 4800, 9600, 19200 }; BaudBox.SelectedItem = prefs.Baud;
        FlowBox.ItemsSource = new[] { "RTS/CTS (Hardflagging) — önerilen", "Yok (None)" }; FlowBox.SelectedIndex = prefs.Flow;
        ParityBox.ItemsSource = new[] { "None", "Even", "Odd" }; ParityBox.SelectedIndex = prefs.Parity;
        IntervalBox.Text = prefs.Interval.ToString(); TimeoutBox.Text = prefs.Timeout.ToString();
        CompressBox.IsChecked = FastCaptureBox.IsChecked = prefs.Compressed; AutoSaveBox.IsChecked = prefs.AutoSave; FolderBox.Text = prefs.Folder;
        FastFormatBox.ItemsSource = new[] { "RLE — dengeli aktarım", "PCX — alternatif kayıpsız biçim" }; FastFormatBox.SelectedIndex = prefs.FastFormat == "PCX" ? 1 : 0;
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) StartupBox.IsChecked = key?.GetValue("KFKScope") != null || key?.GetValue("ScopeDesk") != null;
        RefreshPorts(); if (!string.IsNullOrWhiteSpace(prefs.Port)) PortBox.Text = prefs.Port;
        SetPage(0);
        UpdateConnection();
    }
    private void Status(string text) { if (!closing) StatusText.Text = text; }
    private void SetPage(int index)
    {
        if (index != 1 && preview != null) StopPreview();
        Pages.SelectedIndex = index;
        UpdateTransferVisibility();
        var titles = new[] { "Ekran yakalama", "Dalga verileri", "Cihaz ayarları", "Tercihler", "Bağlantı rehberi", "Deney oturumları" };
        var subtitles = new[] { "Cihaz ekranını al, not ekle ve paylaş.", "Örnekleri gerçek birimleriyle incele ve dışa aktar.", "Ölçüm düzenini kaydet ve daha sonra geri yükle.", "Bağlantıyı ve kaynak kullanımını ihtiyacına göre ayarla.", "TPS2012B ile ilk bağlantı ve sorun giderme.", "Dalga, ekran ve ayar kayıtlarını bir arada sakla." };
        PageTitle.Text = titles[index]; PageSubtitle.Text = subtitles[index];
        var navigation = new[] { NavScreen, NavWaves, NavSetup, NavPreferences, NavGuide, NavExperiment };
        for (int i = 0; i < navigation.Length; i++)
        {
            navigation[i].Background = i == index ? Theme.Brush("Secondary") : Brushes.Transparent;
            navigation[i].Foreground = Theme.Brush(i == index ? "Accent" : "Muted");
            navigation[i].BorderBrush = i == index ? Theme.Brush("Line") : Brushes.Transparent;
        }
    }
    private void Navigate(object sender, RoutedEventArgs e) => SetPage(int.Parse((string)((Button)sender).Tag));
    private void RefreshPorts()
    {
        string before = PortBox.Text;
        var ports = SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToArray();
        PortBox.ItemsSource = ports;
        PortBox.Text = ports.Contains(before) ? before : ports.FirstOrDefault() ?? "";
        PortBox.ToolTip = ports.Length == 0 ? "COM portu bulunamadı. USB kablosunu/sürücüyü kontrol edin; portu elle de yazabilirsiniz." : "USB–RS232 dönüştürücünün COM portunu seçin.";
    }
    private void RefreshClick(object sender, RoutedEventArgs e) => Safe(() => { RefreshPorts(); Status(PortBox.Items.Count == 0 ? "COM portu bulunamadı. Kabloyu ve dönüştürücü sürücüsünü kontrol et." : "Port listesi yenilendi."); });
    private void UpdateConnection()
    {
        ConnectionState.Text = demo ? "●  DEMO · cihaz bağlı değil" : session != null ? "●  TPS2012B bağlı" : "○  Cihaz bağlı değil";
        ConnectionState.Foreground = Theme.Brush(Connected ? "Accent" : "Muted");
        DeviceInfo.Text = demo ? "Ekran: örnek BMP kayıtları\nDalga / ayar: sentetik" : session != null ? session.Identity + $"\n{PortBox.Text} · {BaudBox.Text} · {(FlowBox.SelectedIndex == 0 ? "RTS/CTS" : "None")}" : "RS232 / USB–RS232";
        ConnectButton.Content = demo ? "Demodan çık" : Connected ? "Bağlantıyı kes" : "Bağlan";
        CaptureButton.Content = demo ? "↓  Örnek kaydı göster" : "↓  Cihaz ekranını al";
        LiveButton.Content = live != null ? "Ⅱ  İzlemeyi durdur" : demo ? "▷  Örnekleri oynat" : "▷  Canlı izle";
        PreviewButton.Content = preview != null ? "Önizlemeyi durdur" : "Dalga önizle…";
        PreviewButton.IsEnabled = preview != null || (!busy && Connected);
        CaptureMeasurementButton.IsEnabled = !busy && Connected;
        FindButton.IsEnabled = !busy && session == null;
        PortBox.IsEnabled = BaudBox.IsEnabled = RefreshButton.IsEnabled = !Connected && !busy;
        FastCaptureBox.IsEnabled = CompressBox.IsEnabled = FastFormatBox.IsEnabled = !busy;
        SpeedButton.IsEnabled = !busy && session?.BaudRate is < 19200;
        SpeedButton.Content = session?.BaudRate == 19200 ? "✓  19200 baud" : "↯  19200 baud";
    }
    private void Disconnect()
    {
        StopLive(); var old = session; session = null; demo = false;
        try { old?.Dispose(); } catch { }
        UpdateConnection();
    }
    private bool Ready(bool device = true)
    {
        if (busy) { Status("Aktarım sürüyor; tamamlanmasını bekle veya İptal'e bas."); return false; }
        if (device && !Connected) { Status("Önce bir cihaz bağla veya Demo ile dene'ye bas."); return false; }
        return true;
    }
    private async Task<bool> Run(string title, Func<CancellationToken, Task> action, bool device = true)
    {
        if (!Ready(device)) return false;
        busy = true; operation = new(); var watch = Stopwatch.StartNew();
        CancelButton.Visibility = Visibility.Visible; ConnectButton.IsEnabled = false; UpdateConnection();
        Status(title + "…");
        bool success = false;
        try { await action(operation.Token); success = true; Status(title + $" tamamlandı · {watch.Elapsed.TotalSeconds:0.0} s" + (demo ? " · DEMO" : "")); }
        catch (Exception) when (operation.IsCancellationRequested) { Disconnect(); Status("İptal edildi. Yeni aktarım için tekrar bağlan."); }
        catch (Exception ex)
        {
            Disconnect(); Status("İşlem tamamlanamadı: " + ex.Message);
            if (!closing) MessageBox.Show(this, ex.Message + "\n\nPort kapatıldı. Kablo ve cihaz ayarlarını kontrol edip tekrar bağlanın.", "KFKScope", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            busy = false; operation.Dispose(); operation = null;
            if (!closing) { CancelButton.Visibility = live == null && preview == null ? Visibility.Collapsed : Visibility.Visible; ConnectButton.IsEnabled = true; UpdateConnection(); }
        }
        return success;
    }
    private async void ConnectClick(object sender, RoutedEventArgs e)
    {
        if (!Ready(false)) return;
        if (Connected) { Disconnect(); Status("Bağlantı kapatıldı."); return; }
        string port;
        try { port = ConnectionProfile.NormalizePort(PortBox.Text); } catch (ArgumentException ex) { Status(ex.Message); return; }
        int baud = (int)(BaudBox.SelectedItem ?? 9600);
        var handshake = FlowBox.SelectedIndex == 0 ? Handshake.RequestToSend : Handshake.None;
        var parity = ParityBox.SelectedIndex switch { 1 => Parity.Even, 2 => Parity.Odd, _ => Parity.None };
        await Run("Cihaz bağlantısı", async ct => {
            ScopeSession? pending = null;
            try {
                pending = await Task.Run(() => {
                    var wire = new SerialWire(port, baud, handshake, parity, 1000);
                    var s = new ScopeSession(wire);
                    try { wire.Reset(); s.Identify(ct); return s; } catch { s.Dispose(); throw; }
                }, ct);
                if (closing || ct.IsCancellationRequested) { pending.Dispose(); ct.ThrowIfCancellationRequested(); return; }
                session = pending; prefs.Port = port; prefs.Baud = baud; prefs.Flow = FlowBox.SelectedIndex; prefs.Parity = ParityBox.SelectedIndex; prefs.Save();
                var active = await Task.Run(() => pending.GetActiveSources(ct), ct); SetActiveSources(active); UpdateConnection();
            } catch { pending?.Dispose(); throw; }
        }, false);
    }
    private void SetActiveSources(string[] active)
    {
        foreach (var (box, source) in new[] { (Ch1,"CH1"), (Ch2,"CH2"), (MathChannel,"MATH"), (RefA,"REFA"), (RefB,"REFB") })
        { box.IsEnabled = active.Contains(source); box.IsChecked = active.Contains(source); }
    }
    private async void FindClick(object sender, RoutedEventArgs e)
    {
        if (!Ready(false)) return;
        var ports = SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToList();
        if (ports.Count == 0) { Status("Windows COM portu bulamadı. USB kablosunu tak ve sürücü rehberindeki FTDI kontrolünü yap."); return; }
        string chosen = PortBox.Text.Trim();
        if (ports.Contains(chosen)) { ports.Remove(chosen); ports.Insert(0, chosen); }
        Disconnect();
        int baud = (int)(BaudBox.SelectedItem ?? 9600); var flow = FlowBox.SelectedIndex == 0 ? Handshake.RequestToSend : Handshake.None;
        var parity = ParityBox.SelectedIndex switch { 1 => Parity.Even, 2 => Parity.Odd, _ => Parity.None };
        await Run("TPS2012B araması", async ct => {
            var progress = new Progress<ConnectionProfile>(p => Status("Cihaz aranıyor · " + p.Description));
            var found = await Task.Run(() => ScopeDiscovery.Find(ConnectionProfile.Candidates(ports, baud, flow, parity),
                p => new SerialWire(p.Port,p.Baud,p.Flow,p.Parity,1000),ct,p => ((IProgress<ConnectionProfile>)progress).Report(p)),ct);
            session = found.Session; ct.ThrowIfCancellationRequested();
            PortBox.Text = found.Profile.Port; BaudBox.SelectedItem = found.Profile.Baud; FlowBox.SelectedIndex = found.Profile.Flow == Handshake.RequestToSend ? 0 : 1;
            prefs.Port = found.Profile.Port; prefs.Baud = found.Profile.Baud; prefs.Flow = FlowBox.SelectedIndex; prefs.Parity = ParityBox.SelectedIndex; prefs.Save();
            SetActiveSources(await Task.Run(() => found.Session.GetActiveSources(ct), ct)); UpdateConnection();
        }, false);
    }
    public void StartDemo()
    {
        if (!Ready(false)) return;
        Disconnect(); demo = true; demoFrame = 0; foreach(var box in new[] { Ch1,Ch2,MathChannel,RefA,RefB }) box.IsEnabled = true;
        Ch1.IsChecked = Ch2.IsChecked = true; UpdateConnection(); SetImage(Imaging.Demo(), "ÖRNEK KAYIT · " + Imaging.DemoTitle(0) + " · cihaz bağlı değil");
        Status("Demo açık. Ekranlar paylaştığın eski BMP kayıtları; canlı cihaz bağlantısı yok.");
    }
    private void DemoClick(object sender, RoutedEventArgs e) => StartDemo();
    private void SetImage(BitmapSource value, string info, DateTimeOffset? capturedAt = null)
    {
        image = value; imageOrigin = info; imageCapturedAt = capturedAt;
        CaptureImage.Source = image; EmptyScreen.Visibility = Visibility.Collapsed; FrameInfo.Text = info;
        UpdatePopout();
    }
    private void UpdatePopout()
    {
        if (popoutImage != null) popoutImage.Source = image;
        if (popoutLabel != null) popoutLabel.Text = FrameInfo.Text + (string.IsNullOrWhiteSpace(imageNote) ? "" : "\n" + imageNote);
    }
    private void RefreshTransferDetails()
    {
        string elapsed = transferWatch.Elapsed.TotalSeconds.ToString("0.0");
        if (captureIsDemo && !transferring) { TransferDetails.Text = $"DEMO · cihazdan aktarım yapılmadı · {elapsed} s"; return; }
        if (transferProgress?.TotalBytes is int length)
        {
            var p = transferProgress;
            string rate = p.BytesPerSecond > 0 ? $" · {p.BytesPerSecond / 1024:0.00} KiB/s" : "";
            double? remaining = p.RemainingSeconds;
            string eta = remaining is > 0 ? $" · tahmini {remaining:0} s kaldı" : "";
            TransferDetails.Text = $"{p.ReceivedBytes / 1024.0:0.0} / {length / 1024.0:0.0} KiB{rate} · {elapsed} s{(transferring ? eta : "")}";
        }
        else if (transferProgress?.TotalRows is int rows)
        {
            var p = transferProgress;
            string eta = p.RemainingSeconds is > 0 ? $" · tahmini {p.RemainingSeconds:0} s kaldı" : "";
            TransferDetails.Text = $"{p.ReceivedBytes / 1024.0:0.0} KiB · {p.CompletedRows}/{rows} satır · {p.BytesPerSecond / 1024:0.00} KiB/s · {elapsed} s{(transferring ? eta : "")}";
        }
        else TransferDetails.Text = $"Cihazın ekran çıktısı bekleniyor · {elapsed} s";
    }
    private void UpdateTransferVisibility() => TransferPanel.Visibility =
        transferring || (Pages.SelectedIndex == 0 && captureSequence > 0) ? Visibility.Visible : Visibility.Collapsed;
    private void ShowTransfer(TransferProgress value)
    {
        transferProgress = value;
        TransferBar.Value = value.Percent ?? 0;
        TransferPercent.Text = value.Percent is int percent ? $"%{percent}" : "%0";
        TransferTitle.Text = value.Percent == null ? "Cihaz hazırlanıyor" : value.Percent == 100 ? "Görüntü doğrulanıyor" : "Ekran aktarılıyor";
        RefreshTransferDetails();
    }
    private void FastCaptureClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (!Ready(false)) return;
        prefs.Compressed = FastCaptureBox.IsChecked == true; CompressBox.IsChecked = prefs.Compressed; prefs.Save();
        Status(prefs.Compressed ? $"Hızlı aktarım açık · kayıpsız {prefs.FastFormat}." : "Standart BMP aktarımı seçildi.");
    });
    private async void SpeedClick(object sender, RoutedEventArgs e)
    {
        StopLive();
        if (session == null) return;
        int baud = (int)(BaudBox.SelectedItem ?? 9600);
        bool success = await Run("Bağlantıyı hızlandırma", async ct => {
            var local = session!; baud = await Task.Run(() => local.EnableFastBaud(ct), ct);
            BaudBox.SelectedItem = baud; prefs.Baud = baud; prefs.Save(); UpdateConnection();
        });
        if (success) Status(baud == 19200 ? "Bağlantı 19200 baud olarak doğrulandı · seri hat kapasitesi iki katına çıktı." : $"Cihaz {baud} baud'da doğrulandı; mevcut hız korundu.");
    }
    private async Task<bool> Capture()
    {
        bool started = false, demoCapture = demo; int sequence = captureSequence + 1;
        bool success = await Run("Ekran yakalama", async ct => {
        captureSequence = sequence; started = true; transferring = true; captureIsDemo = demoCapture; transferWatch.Restart();
        TransferPanel.Visibility = Visibility.Visible; ShowTransfer(new(0, null, TimeSpan.Zero)); transferTimer.Start();
        try {
        bool ink = InkBox.IsChecked == true; bool compressed = prefs.Compressed;
        string format = compressed ? prefs.FastFormat : "BMP";
        BitmapSource frame;
        if (demo) {
            await Task.Delay(120, ct); frame = Imaging.Demo(demoFrame++);
            int sampleBytes = frame.PixelWidth * frame.PixelHeight * 4;
            ShowTransfer(new(sampleBytes, sampleBytes, transferWatch.Elapsed));
        }
        else
        {
            var local = session!;
            TransferProgress? lastReadProgress = null;
            var progress = new Progress<TransferProgress>(p => { if (transferring && sequence == captureSequence) ShowTransfer(p); });
            var bytes = await Task.Run(() => local.Capture(ink, format, prefs.Timeout, ct, p => { lastReadProgress = p; ((IProgress<TransferProgress>)progress).Report(p); }), ct);
            ShowTransfer(new(bytes.Length, bytes.Length, lastReadProgress?.Elapsed ?? transferWatch.Elapsed));
            frame = await Task.Run(() => Imaging.Decode(bytes), ct);
        }
        SetImage(frame, (demo ? "ÖRNEK KAYIT · " + Imaging.DemoTitle(demoFrame - 1) : "TPS2012B · " + DateTime.Now.ToString("HH:mm:ss")) + " · " + frame.PixelWidth + " × " + frame.PixelHeight,
            demo ? null : DateTimeOffset.Now);
        if (prefs.AutoSave) { Directory.CreateDirectory(prefs.Folder); Imaging.Save(Annotated(), Path.Combine(prefs.Folder, Stamp("Ekran", ".png"))); }
        TransferBar.Value = 100; TransferPercent.Text = "%100";
        TransferTitle.Text = demoCapture ? "Örnek kayıt açıldı · DEMO" : $"Ekran alındı · {(compressed ? "kayıpsız " + format : "BMP")} · {BaudBox.Text} baud";
        } finally { transferring = false; transferTimer.Stop(); transferWatch.Stop(); RefreshTransferDetails(); UpdateTransferVisibility(); }
        });
        if (started && !success) { TransferTitle.Text = "Aktarım tamamlanmadı"; TransferDetails.Text = StatusText.Text; }
        return success;
    }
    private async void CaptureClick(object sender, RoutedEventArgs e) { if (live != null) StopLive(); await Capture(); }
    private async void LiveClick(object sender, RoutedEventArgs e)
    {
        if (live != null) { StopLive(); Status("Canlı izleme durdu."); return; }
        if (!Ready()) return;
        StopPreview();
        live = new(); var thisLive = live; LiveButton.Content = "Ⅱ  İzlemeyi durdur"; CancelButton.Visibility = Visibility.Visible;
        try
        {
            while (!thisLive.IsCancellationRequested && Connected && !closing)
            {
                if (WindowState == WindowState.Minimized && (popout == null || popout.WindowState == WindowState.Minimized))
                { await Task.Delay(1000, thisLive.Token); continue; }
                if (!busy && !await Capture()) break;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(50, prefs.Interval * 1000)), thisLive.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(live, thisLive)) StopLive(); thisLive.Dispose(); }
    }
    private void StopLive()
    {
        StopPreview();
        var old = live; live = null; old?.Cancel(); LiveButton.Content = demo ? "▷  Örnekleri oynat" : "▷  Canlı izle";
        if (!busy) CancelButton.Visibility = Visibility.Collapsed;
    }
    private void CancelClick(object sender, RoutedEventArgs e)
    {
        StopLive(); operation?.Cancel();
        var old = session; session = null; demo = false;
        if (old != null) _ = Task.Run(() => { try { old.Dispose(); } catch { } });
        UpdateConnection(); Status("Durduruluyor; port kapatılıyor.");
    }
    private void PopoutClick(object sender, RoutedEventArgs e)
    {
        if (popout != null) { popout.Activate(); return; }
        var panel = new DockPanel { Margin = new Thickness(18) };
        popoutLabel = new TextBlock { Foreground = Theme.Brush("Muted"), Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(popoutLabel, Dock.Bottom); panel.Children.Add(popoutLabel);
        popoutImage = new Image { Stretch = Stretch.Uniform }; panel.Children.Add(popoutImage);
        popout = new Window { Title = "KFKScope · Canlı ekran", Width = 850, Height = 680, MinWidth = 400, MinHeight = 300, Background = Theme.Brush("Canvas"), Content = panel, Owner = this };
        popout.Closed += (_, _) => { popout = null; popoutImage = null; popoutLabel = null; };
        UpdatePopout(); popout.Show();
    }
    private void NoteChanged(object sender, TextChangedEventArgs e) { imageNote = NoteBox.Text; UpdatePopout(); }
    private BitmapSource Annotated() => Imaging.Annotate(image ?? throw new InvalidOperationException("Önce bir ekran görüntüsü al veya görsel aç."), imageNote);
    private string Stamp(string prefix, string extension) => (demo ? "DEMO_" : "") + prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + extension;
    private string? SavePath(string filter, string fileName)
    {
        var dialog = new SaveFileDialog { Filter = filter, FileName = fileName, InitialDirectory = Directory.Exists(prefs.Folder) ? prefs.Folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private string? OpenPath(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true }; return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private void Safe(Action action) { try { action(); } catch (Exception ex) { Status(ex.Message); MessageBox.Show(this, ex.Message, "KFKScope", MessageBoxButton.OK, MessageBoxImage.Warning); } }
    private void OpenImageClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (!Ready(false)) return; StopLive(); var path = OpenPath("Görseller|*.png;*.bmp;*.rle;*.pcx;*.jpg;*.jpeg;*.tif;*.tiff|Tüm dosyalar|*.*");
        if (path == null) return;
        if (new FileInfo(path).Length > 32_000_000) throw new InvalidDataException("Görsel dosyası 32 MB sınırını aşıyor.");
        var frame = Imaging.Decode(File.ReadAllBytes(path));
        if (frame.PixelWidth > 10000 || frame.PixelHeight > 10000) throw new InvalidDataException("Görsel boyutu çok büyük.");
        SetImage(frame, "Dosya · " + Path.GetFileName(path)); Status("Görsel açıldı.");
    });
    private void SaveImageClick(object sender, RoutedEventArgs e) => Safe(() => { var source = Annotated(); var path = SavePath("PNG görüntü|*.png|BMP görüntü|*.bmp|JPEG görüntü|*.jpeg|TIFF görüntü|*.tif", Stamp("Ekran", ".png")); if (path != null) { Imaging.Save(source, path); Status("Görüntü kaydedildi: " + path); } });
    private void CopyImageClick(object sender, RoutedEventArgs e) => Safe(() => { Clipboard.SetImage(Annotated()); Status("Notuyla birlikte görüntü panoya kopyalandı."); });
    private void PrintClick(object sender, RoutedEventArgs e) => Safe(() => {
        var frame = Annotated(); var dialog = new PrintDialog(); if (dialog.ShowDialog() != true) return;
        var visual = new Image { Source = frame, Width = dialog.PrintableAreaWidth, Height = dialog.PrintableAreaHeight, Stretch = Stretch.Uniform };
        visual.Measure(new Size(visual.Width, visual.Height)); visual.Arrange(new Rect(0, 0, visual.Width, visual.Height)); dialog.PrintVisual(visual, "KFKScope ekran görüntüsü");
    });
    private static List<Waveform> DemoWaves(IEnumerable<string> sources, double phase = 0)
    {
        int k = 0; return sources.Select(s => {
            int c = k++; var x = Enumerable.Range(0, 2500).Select(i => (i - 1250) * 1e-6).ToArray();
            return new Waveform(s, x, x.Select(t => (c == 0 ? 2.5 : 1.2) * Math.Sin(2 * Math.PI * 1000 * t + c * .8 + phase)).ToArray(), "s", "V", "DEMO", "DEMO · gerçek ölçüm değil");
        }).ToList();
    }
    private async void WavesClick(object sender, RoutedEventArgs e) => await FetchWaves();
    private async void RefreshChannelsClick(object sender, RoutedEventArgs e) => await Run("Etkin kanalları okuma",async ct => {
        StopLive(); var active = demo ? new[] { "CH1", "CH2" } : await Task.Run(() => session!.GetActiveSources(ct),ct); SetActiveSources(active);
    });
    private Task<bool> FetchWaves()
    {
        string[] sources = SelectedSources();
        if (sources.Length == 0) { Status("En az bir kanal seç."); return Task.FromResult(false); }
        return Run("Dalga verisi aktarımı", async ct => {
        StopLive();
        DateTimeOffset startedAt = DateTimeOffset.Now;
        var captured = demo ? DemoWaves(sources) : await Task.Run(() => session!.CaptureWaves(sources, ct), ct);
        DisplayWaves(captured, demo ? "DEMO · sentetik" : session!.Identity, startedAt, paired: true);
        });
    }
    private void RequireWaves() { if (waves.Count == 0) throw new InvalidOperationException("Önce dalga verilerini al veya CSV aç."); }
    private void SaveCsvClick(object sender, RoutedEventArgs e) => Safe(() => {
        RequireWaves();
        var dialog = new SaveFileDialog { Filter = "CSV — yan yana kanallar|*.csv|Kanal başına ayrı CSV|*.csv|Sekmeyle ayrılmış metin|*.txt|KFKScope CSV — uzun tablo|*.csv", FileName = Stamp("Dalga", ".csv"), InitialDirectory = Directory.Exists(prefs.Folder) ? prefs.Folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(this) == true) {
            var path = dialog.FileName;
            if (dialog.FilterIndex == 2)
            {
                var targets = waves.Select(w => Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+"_"+w.Source+".csv")).ToArray();
                if (targets.Any(target => File.Exists(target) || File.Exists(Path.ChangeExtension(target, ".metadata.json"))) &&
                    MessageBox.Show(this,"Bazı kanal dosyaları zaten var. Üzerlerine yazılsın mı?","CSV kaydet",MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                for (int i = 0; i < waves.Count; i++) WriteWaveExport(targets[i], WaveTable.Write([waves[i]]), [waves[i]]);
            }
            else WriteWaveExport(path, dialog.FilterIndex switch { 3 => WaveTable.Write(waves,'\t'), 4 => WaveCsv.Write(waves), _ => WaveTable.Write(waves) }, waves);
            Status("Örnek verileri ve ölçek/cihaz bilgileri kaydedildi.");
        }
    });
    private void WriteWaveExport(string path, string text, IReadOnlyList<Waveform> exported)
    {
        var encoding = new UTF8Encoding(true);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        var metadata = new WaveMetadata(wavesCapturedAt, DateTimeOffset.Now, exported.Any(w => w.Instrument.StartsWith("DEMO")),
            waveNote.Length > 0 ? waveNote : imageNote, exported.Select(w => new WaveDescription(w.Source, w.Preamble, w.Instrument, w.Format, w.XUnit, w.YUnit)).ToArray(),
            waveOrigin, waveLabels, WaveMetadata.Fingerprint(bytes), pairedCapture && exported.Count > 1);
        File.WriteAllBytes(path, bytes);
        File.WriteAllText(Path.ChangeExtension(path, ".metadata.json"), System.Text.Json.JsonSerializer.Serialize(metadata, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
    private void CopyCsvClick(object sender, RoutedEventArgs e) => Safe(() => { RequireWaves(); Clipboard.SetText(WaveTable.Write(waves,'\t',CultureInfo.CurrentCulture)); Status("Örnekler Windows'un sayı biçimiyle Excel'e yapıştırılabilir sütunlara kopyalandı."); });
    private void OpenCsvClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (!Ready(false)) return; StopLive(); var path = OpenPath("Dalga verileri (CSV/TXT)|*.csv;*.txt"); if (path == null) return;
        var (parsed, metadata) = WaveMetadata.Read(path);
        DisplayWaves(parsed, metadata?.Origin ?? "Dosya · " + Path.GetFileName(path), metadata?.CapturedAt, metadata?.Labels,
            paired: metadata?.Paired == true, note: metadata?.Note ?? "");
        Status("Veri dosyası açıldı · " + Path.GetFileName(path));
    });
    private void ResetPlotClick(object sender, RoutedEventArgs e) => Plot.Reset();
    private void SavePlotClick(object sender, RoutedEventArgs e) => Safe(() => {
        RequireWaves(); var path = SavePath("PNG grafik|*.png", Stamp("Grafik", ".png"));
        if (path != null) { Imaging.Save(Imaging.Annotate(Imaging.Render(Plot, 2), (waves.Any(w => w.Instrument.StartsWith("DEMO")) ? "DEMO · " : "") + (waveNote.Length > 0 ? waveNote : imageNote)), path); Status("Grafik kaydedildi."); }
    });
    private void TableClick(object sender, RoutedEventArgs e) => Safe(() => {
        RequireWaves(); var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = true, EnableRowVirtualization = true, EnableColumnVirtualization = true, CanUserAddRows = false, Margin = new Thickness(16), ItemsSource = waves.SelectMany(w => w.X.Select((x, i) => new { Kanal = w.Source, Örnek = i, X = x, Y = w.Y[i], XBirimi = w.XUnit, YBirimi = w.YUnit })).ToList() };
        new Window { Title = "KFKScope · Örnek tablosu", Width = 850, Height = 600, Owner = this, Content = grid }.Show();
    });
    private const string DemoSetup = ":ACQUIRE:STOPAFTER RUNSTOP;STATE 1;MODE SAMPLE;NUMAVG 16;:CH1:SCALE 1.0E0;COUPLING DC;PROBE 10;:CH2:SCALE 5.0E-1;COUPLING DC;PROBE 10;:HORIZONTAL:MAIN:SCALE 2.5E-4;:TRIGGER:MAIN:MODE AUTO;:HEADER 0";
    private void DisplaySetup(string commands, string origin, DateTimeOffset? capturedAt = null)
    {
        setup = commands;
        setupSource = origin;
        setupCapturedAt = capturedAt;
        SetupText.Text = string.Join(";\n", Waveform.SplitQuoted(commands, ';'));
        SetupOrigin.Text = Describe(origin, capturedAt);
    }
    private async void GetSetupClick(object sender, RoutedEventArgs e) => await FetchSetup();
    private Task<bool> FetchSetup() => Run("Cihaz ayarlarını okuma", async ct => {
        StopLive(); var commands = demo ? DemoSetup : await Task.Run(() => session!.GetSettings(ct), ct);
        SettingsCodec.Validate(commands); setupIdentity = demo ? "DEMO" : session!.Identity;
        DisplaySetup(commands, demo ? "DEMO · sentetik ayarlar" : "Cihazdan", demo ? null : DateTimeOffset.Now);
    });
    private void OpenSetupClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (!Ready(false)) return; StopLive(); var path = OpenPath("Ayar dosyaları|*.json;*.set;*.txt|Tüm dosyalar|*.*"); if (path == null) return;
        if (new FileInfo(path).Length > 524288) throw new InvalidDataException("Ayar dosyası çok büyük.");
        var text = File.ReadAllText(path); var commands = SettingsCodec.Decode(text);
        setupIdentity = text.TrimStart('\uFEFF').TrimStart().StartsWith('{') ? System.Text.Json.JsonSerializer.Deserialize<SetupFile>(text.TrimStart('\uFEFF'))!.Identity : "SCPI dosyası / kimlik bilgisi yok";
        DisplaySetup(commands, "Dosya · " + Path.GetFileName(path));
    });
    private void SaveSetupClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (setup.Length == 0) throw new InvalidOperationException("Önce ayarları al veya bir dosya aç.");
        var path = SavePath("KFKScope ayarları|*.json|SCPI ayar metni (SET?)|*.set", Stamp("Ayarlar", ".json"));
        if (path != null) { File.WriteAllText(path, Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ? SettingsCodec.Encode(setup, setupIdentity) : setup); Status("Ayar dosyası kaydedildi."); }
    });
    private void CopySetupClick(object sender, RoutedEventArgs e) => Safe(() => { if (setup.Length == 0) throw new InvalidOperationException("Ayar bilgisi yok."); Clipboard.SetText(setup); Status("Ayar metni panoya kopyalandı."); });
    private async void SendSetupClick(object sender, RoutedEventArgs e)
    {
        if (!Ready()) return;
        if (setup.Length == 0) { Status("Önce ayar dosyası aç veya cihazdan ayarları al."); return; }
        StopLive();
        if (MessageBox.Show(this, "Görüntülenen ayarlar bağlı TPS2012B'ye gönderilecek. Dikey ölçek, zaman tabanı ve tetikleme ayarları değişebilir.\nKaynak: " + setupIdentity + "\n\nDevam edilsin mi?" + (demo ? "\n\nDEMO: Gerçek cihaza veri gönderilmeyecek." : ""), "Cihaz ayarlarını uygula", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        string text = setup;
        await Run("Ayarları cihaza gönderme", async ct => { if (demo) await Task.Delay(150, ct); else await Task.Run(() => session!.ApplySettings(text, ct), ct); });
    }
    private void SavePreferencesClick(object sender, RoutedEventArgs e) => Safe(() => {
        if (!int.TryParse(IntervalBox.Text, out int interval) || interval is < 0 or > 120) throw new InvalidOperationException("Canlı bekleme süresi 0–120 saniye olmalı.");
        if (!int.TryParse(TimeoutBox.Text, out int timeout) || timeout is < 30 or > 1200) throw new InvalidOperationException("Zaman aşımı 30–1200 saniye olmalı.");
        Directory.CreateDirectory(FolderBox.Text);
        prefs.Interval = interval; prefs.Timeout = timeout; prefs.Compressed = CompressBox.IsChecked == true; FastCaptureBox.IsChecked = prefs.Compressed; prefs.AutoSave = AutoSaveBox.IsChecked == true;
        prefs.FastFormat = FastFormatBox.SelectedIndex == 1 ? "PCX" : "RLE";
        prefs.Folder = FolderBox.Text; prefs.Flow = FlowBox.SelectedIndex; prefs.Parity = ParityBox.SelectedIndex;
        prefs.Port = PortBox.Text; prefs.Baud = (int)(BaudBox.SelectedItem ?? 9600); prefs.Save();
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (StartupBox.IsChecked == true) key.SetValue("KFKScope", "\"" + Environment.ProcessPath + "\""); else key.DeleteValue("KFKScope", false);
        key.DeleteValue("ScopeDesk", false);
        Status("Tercihler kaydedildi.");
    });
    private void ChooseFolderClick(object sender, RoutedEventArgs e) => Safe(() => { var dialog = new OpenFolderDialog { Title = "Kayıt klasörünü seç" }; if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName; });
    private static void Launch(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    private void OpenFolder(object sender, RoutedEventArgs e) => Safe(() => { Directory.CreateDirectory(prefs.Folder); Launch(prefs.Folder); });
    private static string RootFolder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    private void DriverFolderClick(object sender, RoutedEventArgs e) => Safe(() => Launch(Path.Combine(RootFolder, "drivers")));
    private void SchoolGuideClick(object sender, RoutedEventArgs e) => Safe(() => Launch(Path.Combine(RootFolder,"EskiUyg","Textronix_osiloskop_program_kurulumu.pdf")));
    private void DeviceManagerClick(object sender, RoutedEventArgs e) => Safe(() => Launch("devmgmt.msc"));
    private async void DiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (!Ready(false)) return;
        var path = SavePath("Bağlantı raporu|*.txt", Stamp("Baglanti", ".txt")); if (path == null) return;
        try
        {
            var result = await Task.Run(() => {
                var psi = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-NonInteractive"); psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add("[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPClass -eq 'Ports' -or ($_.PNPDeviceID -like 'USB*' -and ($_.ConfigManagerErrorCode -ne 0 -or $_.PNPDeviceID -match 'VID_(0403|10C4|1A86|067B)')) } | Select-Object Name,PNPDeviceID,ConfigManagerErrorCode | Format-List | Out-String -Width 220");
                using var p = Process.Start(psi)!; var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(15000)) { p.Kill(true); throw new TimeoutException("Tanılama zaman aşımı."); }
                return output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
            });
            File.WriteAllText(path, $"KFKScope 1.3.0 · {DateTimeOffset.Now:O}\nPort: {PortBox.Text}\nBaud: {BaudBox.Text}\nKimlik: {session?.Identity ?? (demo ? "DEMO" : "Bağlı değil")}\n\n" + result, Encoding.UTF8);
            Status("Bağlantı raporu kaydedildi: " + path);
        } catch (Exception ex) { Status(ex.Message); }
    }
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (!selfTesting && !AllowDiscardExperiment()) { e.Cancel = true; return; }
        transferTimer.Stop();
        closing = true; operation?.Cancel(); StopLive(); var old = session; session = null;
        if (old != null) _ = Task.Run(() => { try { old.Dispose(); } catch { } });
        popout?.Close();
    }
    public async Task SelfTest(string folder)
    {
        selfTesting = true;
        Directory.CreateDirectory(folder); prefs.AutoSave = false; UpdateLayout();
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-disconnected.png"));
        PortBox.ApplyTemplate();
        var edit = (TextBox)PortBox.Template.FindName("PART_EditableTextBox", PortBox);
        string originalPort = PortBox.Text; PortBox.Text = "ASRL3::INSTR";
        if (edit.Text != "ASRL3::INSTR") throw new Exception("Editable port template binding");
        PortBox.Text = originalPort;
        StartDemo(); await Task.Delay(250);
        NoteBox.Text = "Örnek kayıt · DEMO · Canlı cihaz bağlantısı yok.";
        await Capture(); Imaging.Save(Annotated(), Path.Combine(folder, "demo-capture.png"));
        if (TransferBar.Value != 100 || TransferPercent.Text != "%100" || transferTimer.IsEnabled) throw new Exception("Completed capture progress");
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-screen.png"));
        ShowTransfer(new(512, 1024, TimeSpan.FromSeconds(1))); TransferTitle.Text = "DEMO · ilerleme göstergesi testi";
        if (TransferBar.Value != 50 || TransferPercent.Text != "%50") throw new Exception("Byte progress UI");
        UpdateLayout(); Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-progress.png"));
        ShowTransfer(new(1024, 1024, TimeSpan.FromSeconds(2))); TransferTitle.Text = "Örnek kayıt açıldı · DEMO";
        SetPage(1); await FetchWaves(); await Task.Delay(100); UpdateLayout();
        File.WriteAllText(Path.Combine(folder, "demo.csv"), WaveCsv.Write(waves));
        if (WaveCsv.Read(File.ReadAllText(Path.Combine(folder, "demo.csv"))).Count != 2) throw new Exception("CSV roundtrip");
        foreach(char separator in new[]{',','\t'}) {
            string path=Path.Combine(folder,separator==','?"demo-wide.csv":"demo-tab.txt"); File.WriteAllText(path,WaveTable.Write(waves,separator));
            if(WaveTable.Read(File.ReadAllText(path)).Count!=2) throw new Exception("CSV/TXT table roundtrip");
        }
        foreach(var wave in waves) File.WriteAllText(Path.Combine(folder,"demo_"+wave.Source+".csv"),WaveTable.Write([wave]));
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-waves.png"));
        TableClick(this, new RoutedEventArgs()); await Task.Delay(100);
        var table = OwnedWindows.Cast<Window>().Single(w => w.Title.Contains("Örnek tablosu"));
        table.UpdateLayout(); Imaging.Save(Imaging.Render(table), Path.Combine(folder, "ui-table.png")); table.Close();
        Imaging.Save(Imaging.Render(Plot, 2), Path.Combine(folder, "demo-plot.png"));
        SetPage(2); await FetchSetup(); File.WriteAllText(Path.Combine(folder, "demo-setup.json"), SettingsCodec.Encode(setup, "DEMO"));
        if (SettingsCodec.Decode(File.ReadAllText(Path.Combine(folder, "demo-setup.json"))) != setup) throw new Exception("Setup roundtrip");
        await Task.Delay(100); Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-setup.png"));
        await SelfTestExperiment(folder);
        SetPage(3); UpdateLayout(); await Task.Delay(100); Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-preferences.png"));
        FlowBox.IsDropDownOpen = true; await Task.Delay(100);
        var popup = (System.Windows.Controls.Primitives.Popup)FlowBox.Template.FindName("PART_Popup", FlowBox);
        Imaging.Save(Imaging.Render((FrameworkElement)popup.Child), Path.Combine(folder, "ui-dropdown.png"));
        FlowBox.IsDropDownOpen = false;
        SetPage(4); UpdateLayout(); await Task.Delay(100); Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-guide.png"));
        SetPage(0); PopoutClick(this, new RoutedEventArgs()); await Task.Delay(100);
        popout!.UpdateLayout(); Imaging.Save(Imaging.Render(popout), Path.Combine(folder, "ui-popout.png")); popout.Close();
        double widthBefore = Width, heightBefore = Height; Width = MinWidth; Height = MinHeight;
        UpdateLayout(); await Task.Delay(100);
        Imaging.Save(Imaging.Render(this), Path.Combine(folder, "ui-compact.png"));
        Width = widthBefore; Height = heightBefore; UpdateLayout();
        Imaging.VerifyRleDecoders(); Imaging.VerifySampleFidelity(folder);
        var oldClipboard = Clipboard.GetDataObject();
        try {
            Clipboard.SetImage(Annotated()); if (!Clipboard.ContainsImage()) throw new Exception("Image clipboard");
            Clipboard.SetText(WaveCsv.Write(waves)); if (!Clipboard.ContainsText()) throw new Exception("CSV clipboard");
        } finally { if (oldClipboard != null) Clipboard.SetDataObject(oldClipboard, true); else Clipboard.Clear(); }
        // Exercise the same live-loop handlers used by the UI, including minimize and cancellation.
        SetPage(0); int intervalBefore = prefs.Interval; prefs.Interval = 1;
        LiveClick(this, new RoutedEventArgs()); await Task.Delay(450);
        int frameBeforeMinimize = demoFrame;
        WindowState = WindowState.Minimized; await Task.Delay(1600);
        if (demoFrame != frameBeforeMinimize) throw new Exception("Live capture did not pause while minimized");
        WindowState = WindowState.Normal; await Task.Delay(1300);
        if (demoFrame <= frameBeforeMinimize) throw new Exception("Live capture did not resume");
        StopLive(); await Task.Delay(250); int frameAfterStop = demoFrame; await Task.Delay(1100);
        if (demoFrame != frameAfterStop) throw new Exception("Live capture continued after stop");
        StartDemo(); LiveClick(this, new RoutedEventArgs()); await Task.Delay(20); CancelClick(this, new RoutedEventArgs()); await Task.Delay(350);
        if (busy || Connected || live != null) throw new Exception("Cancel did not release operation");
        prefs.Interval = intervalBefore;
        File.WriteAllText(Path.Combine(folder, "ui-test.txt"), "PASS: six original user BMP samples, unchanged 320x300 pixels in BMP/PNG/TIFF roundtrips and after note append, demo capture, annotated PNG, long/wide/per-channel CSV and tab delimited TXT, plot render, setup roundtrip, image/text clipboard with restore, native RLE4/RLE8 decode, byte progress UI completion and 50 percent render, live start/pause-on-minimize/resume/stop, cancellation.\nPASS: experiment workspace, capture, reopen and load, labels, reference comparison and report, CSV metadata reload, CompactFlash fixture, and numeric preview start/stop.\nTests do not open the serial port.");
    }
}
