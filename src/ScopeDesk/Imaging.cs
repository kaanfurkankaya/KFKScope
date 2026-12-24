using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ScopeDesk;

internal static class Imaging
{
    public static BitmapSource Decode(byte[] bytes)
    {
        if (ScopeDesk.Core.PcxCodec.IsHeader(bytes))
        {
            var pixels = ScopeDesk.Core.PcxCodec.Decode(bytes);
            var frame = BitmapSource.Create(pixels.Width,pixels.Height,96,96,PixelFormats.Bgra32,null,pixels.Bgra,pixels.Width*4);
            frame.Freeze(); return frame;
        }
        using var stream = new MemoryStream(bytes);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze(); return image;
    }
    public static BitmapSource Annotate(BitmapSource source, string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return source;
        int width = source.PixelWidth;
        int imageHeight = source.PixelHeight;
        var text = new FormattedText(note, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), width < 640 ? 12 : 15, Brushes.Black, 1) { MaxTextWidth = Math.Max(1, width - 32) };
        int total = imageHeight + (int)Math.Ceiling(text.Height) + 26;
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, total));
            dc.DrawImage(source, new Rect(0, 0, width, imageHeight)); dc.DrawText(text, new Point(16, imageHeight + 12));
        }
        var bitmap = new RenderTargetBitmap(width, total, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); bitmap.Freeze(); return bitmap;
    }
    public static void Save(BitmapSource source, string path)
    {
        BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() switch { ".bmp" => new BmpBitmapEncoder(), ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip }, ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 95 }, _ => new PngBitmapEncoder() };
        encoder.Frames.Add(BitmapFrame.Create(source)); using var file = File.Create(path); encoder.Save(file);
    }
    public static byte[] PngBytes(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    public static BitmapSource Render(FrameworkElement element, double scale = 1)
    {
        double width = element.ActualWidth, height = element.ActualHeight;
        // Render the window background too, while excluding native caption/borders.
        if (element is Window { Content: FrameworkElement content })
        {
            width = content.ActualWidth + content.Margin.Left + content.Margin.Right;
            height = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
        }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element); bitmap.Freeze(); return bitmap;
    }
    private static readonly (string File, string Title)[] samples = [
        ("inductor.bmp", "Bobin akımı"), ("output.bmp", "Çıkış gerilimi / akımı"),
        ("diode-gate.bmp", "Diyot akımı / GS gerilimi"), ("drain-source.bmp", "DS gerilimi"),
        ("input.bmp", "Giriş gerilimi / akımı"), ("capacitor.bmp", "Kapasite akımı / gerilimi")
    ];
    private static readonly BitmapSource?[] sampleCache = new BitmapSource?[samples.Length];
    private static int SampleIndex(int index) => Math.Max(0, index) % samples.Length;
    public static string DemoTitle(int index) => samples[SampleIndex(index)].Title;
    public static BitmapSource Demo(int index = 0)
    {
        int i = SampleIndex(index);
        if (sampleCache[i] != null) return sampleCache[i]!;
        using var stream = typeof(Imaging).Assembly.GetManifestResourceStream("ScopeDesk.Samples." + samples[i].File)
            ?? throw new FileNotFoundException("Örnek osiloskop ekranı bulunamadı.");
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame.Freeze(); sampleCache[i] = frame; return frame;
    }
    public static void VerifySampleFidelity(string folder)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            var source = Demo(i);
            if (source.PixelWidth != 320 || source.PixelHeight != 300) throw new InvalidDataException("Örnek kayıt boyutu değişti.");
            var before = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var original = new byte[320 * 300 * 4]; before.CopyPixels(original, 320 * 4, 0);
            foreach (string extension in new[] { ".bmp", ".png", ".tif" })
            {
                string path = Path.Combine(folder, samples[i].File + extension); Save(source, path);
                var after = new FormatConvertedBitmap(Decode(File.ReadAllBytes(path)), PixelFormats.Bgra32, null, 0);
                var pixels = new byte[original.Length]; after.CopyPixels(pixels, 320 * 4, 0);
                if (!pixels.SequenceEqual(original)) throw new InvalidDataException("Ekran kaydı pikselleri değişti: " + samples[i].Title);
            }
            var note = Annotate(source, "Örnek not");
            if (note.PixelWidth != source.PixelWidth) throw new InvalidDataException("Not eklemek ekranı yeniden boyutlandırdı.");
            var withNote = new FormatConvertedBitmap(note, PixelFormats.Bgra32, null, 0); var top = new byte[original.Length];
            withNote.CopyPixels(new Int32Rect(0, 0, 320, 300), top, 320 * 4, 0);
            if (!top.SequenceEqual(original)) throw new InvalidDataException("Not eklemek özgün ekran piksellerini değiştirdi.");
        }
    }
    public static void VerifyRleDecoders()
    {
        foreach (bool fourBit in new[] { false, true })
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            writer.Write((byte)'B'); writer.Write((byte)'M'); writer.Write(72); writer.Write(0); writer.Write(62);
            writer.Write(40); writer.Write(4); writer.Write(2); writer.Write((short)1); writer.Write((short)(fourBit ? 4 : 8));
            writer.Write(fourBit ? 2 : 1); writer.Write(10); writer.Write(0); writer.Write(0); writer.Write(2); writer.Write(2);
            writer.Write(0); writer.Write(0x00FFFFFF);
            writer.Write(new byte[] { 4, (byte)(fourBit ? 0x11 : 1), 0, 0, 4, 0, 0, 0, 0, 1 });
            writer.Flush(); var frame = Decode(stream.ToArray());
            if (frame.PixelWidth != 4 || frame.PixelHeight != 2) throw new InvalidDataException("RLE decoder size");
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0); var pixels = new byte[32];
            converted.CopyPixels(pixels, 16, 0);
            if (pixels[0] != 0 || pixels[16] != 255) throw new InvalidDataException("RLE decoder pixels");
        }
    }
}
