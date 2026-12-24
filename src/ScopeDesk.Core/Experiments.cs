using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScopeDesk.Core;

public sealed record Experiment(string Title, string Notes, Measurement[] Measurements, int Version = 1);
public sealed record Comparison(Waveform Reference, string Target, double OffsetSeconds);
public sealed record Measurement(string Name, string Notes, Waveform[] Waves, Dictionary<string, string> Labels,
    DateTimeOffset? WaveTime, string WaveOrigin, byte[]? Screen, string ScreenOrigin, DateTimeOffset? ScreenTime,
    string Settings, string Device, string SettingsOrigin, DateTimeOffset? SettingsTime, bool Paired = false, string ScreenNote = "",
    Comparison? Comparison = null);

public static class ExperimentFiles
{
    private const int MaxBytes = 96_000_000;
    public const int MaxMeasurements = 100;

    public static Experiment Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new InvalidDataException("Oturum dosyası 96 MB sınırını aşıyor.");
        var experiment = JsonSerializer.Deserialize<Experiment>(file) ?? throw new InvalidDataException("Oturum boş.");
        Validate(experiment);
        return experiment;
    }

    public static void Save(string path, Experiment experiment)
    {
        Validate(experiment);
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, experiment);
                if (file.Length > MaxBytes) throw new InvalidDataException("Oturum 96 MB sınırını aşıyor.");
                file.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    private static void Validate(Experiment experiment)
    {
        if (experiment.Version != 1 || string.IsNullOrWhiteSpace(experiment.Title) || experiment.Title.Length > 120 ||
            experiment.Notes is null || experiment.Notes.Length > 4000 ||
            experiment.Measurements is null || experiment.Measurements.Length > MaxMeasurements)
            throw new InvalidDataException("Oturum biçimi veya başlığı geçersiz.");
        foreach (var item in experiment.Measurements)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 120 ||
                item.Notes is null || item.Notes.Length > 500 || item.Waves is null || item.Waves.Length > 5 ||
                item.Labels is null || item.Labels.Count > 5 || item.Labels.Any(pair => pair.Value is null or { Length: > 60 }) ||
                item.WaveOrigin is null || item.ScreenOrigin is null || item.SettingsOrigin is null ||
                item.Screen is { Length: 0 or > 32_000_000 } || item.ScreenNote is null or { Length: > 500 } ||
                item.Device is null || item.Settings is null ||
                (item.Waves.Length == 0 && item.Screen is null && item.Settings.Length == 0))
                throw new InvalidDataException("Oturumda geçersiz ölçüm var.");
            foreach (var wave in item.Waves) ValidateWave(wave);
            if (item.Waves.Select(w => w.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() != item.Waves.Length)
                throw new InvalidDataException("Ölçümde tekrarlanan kanal var.");
            if (item.Comparison is { } comparison)
            {
                ValidateWave(comparison.Reference, 1_000_000, 300);
                if (!double.IsFinite(comparison.OffsetSeconds) || Math.Abs(comparison.OffsetSeconds) > 1e9 ||
                    !item.Waves.Any(wave => wave.Source == comparison.Target && wave.XUnit == "s" &&
                        comparison.Reference.XUnit == "s" && wave.YUnit == comparison.Reference.YUnit && wave.YUnit != "?"))
                    throw new InvalidDataException("Oturumda geçersiz referans karşılaştırması var.");
            }
            if (item.Settings.Length > 0) SettingsCodec.Validate(item.Settings);
        }
    }

    private static void ValidateWave(Waveform wave, int maxSamples = 2500, int maxName = 32)
    {
        if (wave is null || string.IsNullOrWhiteSpace(wave.Source) || wave.Source.Length > maxName ||
            wave.X is null || wave.Y is null || wave.X.Length != wave.Y.Length || wave.X.Length < 1 || wave.X.Length > maxSamples ||
            string.IsNullOrWhiteSpace(wave.XUnit) || wave.XUnit.Length > 16 ||
            string.IsNullOrWhiteSpace(wave.YUnit) || wave.YUnit.Length > 16 ||
            wave.Preamble is null || wave.Instrument is null || wave.Format is not ("Y" or "ENV"))
            throw new InvalidDataException("Oturumda geçersiz dalga biçimi var.");
        for (int i = 0; i < wave.X.Length; i++)
        {
            if (!double.IsFinite(wave.X[i]) || !double.IsFinite(wave.Y[i]) || (i > 0 && wave.X[i] < wave.X[i - 1]))
                throw new InvalidDataException("Oturumda geçersiz dalga örneği var.");
        }
    }
}

public sealed record WaveDescription(string Source, string Preamble, string Instrument, string Format, string XUnit, string YUnit);
public sealed record WaveMetadata(DateTimeOffset? CapturedAt, DateTimeOffset SavedAt, bool Demo, string Note,
    WaveDescription[] Waves, string? Origin = null, Dictionary<string, string>? Labels = null, string? Sha256 = null, bool Paired = false)
{
    public static (List<Waveform> Waves, WaveMetadata? Metadata) Read(string path)
    {
        if (new FileInfo(path).Length > 16_000_000) throw new InvalidDataException("CSV/TXT dosyası çok büyük.");
        byte[] content = File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(content));
        var waves = WaveTable.Read(reader.ReadToEnd());
        string sidecar = Path.ChangeExtension(path, ".metadata.json");
        bool channelFromOldExport = false;
        if (!File.Exists(sidecar) && waves.Count == 1)
        {
            string basename = Path.GetFileNameWithoutExtension(path);
            string suffix = "_" + waves[0].Source;
            if (basename.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                sidecar = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, basename[..^suffix.Length] + ".metadata.json");
                channelFromOldExport = true;
            }
        }
        if (!File.Exists(sidecar)) return (waves, null);
        if (new FileInfo(sidecar).Length > 524288) throw new InvalidDataException("CSV ek bilgisi çok büyük.");
        var meta = JsonSerializer.Deserialize<WaveMetadata>(File.ReadAllText(sidecar));
        if (channelFromOldExport && meta?.Sha256 != null) return (waves, null);
        if (meta?.Waves == null || (!channelFromOldExport && meta.Waves.Length != waves.Count) || meta.Note is null ||
            (meta.Sha256 is not null && !string.Equals(meta.Sha256, Fingerprint(content), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("CSV ve .metadata.json eşleşmiyor.");
        var restored = new List<Waveform>();
        foreach (var wave in waves)
        {
            var description = meta.Waves.FirstOrDefault(w => w != null && w.Source == wave.Source && w.XUnit == wave.XUnit && w.YUnit == wave.YUnit);
            if (description?.Preamble is null || description.Instrument is null || description.Format is not ("Y" or "ENV"))
                throw new InvalidDataException("CSV kanal veya eksen bilgisi .metadata.json ile eşleşmiyor.");
            string instrument = meta.Demo && !description.Instrument.StartsWith("DEMO", StringComparison.Ordinal)
                ? "DEMO · " + description.Instrument : description.Instrument;
            restored.Add(wave with { Preamble = description.Preamble, Instrument = instrument, Format = description.Format });
        }
        return (restored, channelFromOldExport ? meta with { Paired = false } : meta);
    }

    public static string Fingerprint(byte[] content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
}

public static class CompactFlash
{
    private static readonly Regex FileName = new(@"^F(?<number>\d{4})(?<part>CH[12]|MTH|RF[AB]|TEK)(?<ext>\.[A-Z0-9]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static Measurement Read(string folder)
    {
        var files = Directory.EnumerateFiles(folder).Select(path => (Path: path, Match: FileName.Match(Path.GetFileName(path))))
            .Where(file => file.Match.Success).ToArray();
        if (files.Length == 0) throw new InvalidDataException("TPS2012B'nin ALLnnnn kayıt klasörünü seçin.");
        if (files.Select(file => file.Match.Groups["number"].Value).Distinct().Count() != 1)
            throw new InvalidDataException("Klasörde birden fazla Save All kaydı var.");

        List<Waveform> waves = [];
        string settings = "";
        byte[]? screen = null;
        var used = new HashSet<string>();
        string origin = "CompactFlash · " + Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        foreach (var (path, match) in files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            string part = match.Groups["part"].Value.ToUpperInvariant();
            string extension = match.Groups["ext"].Value.ToUpperInvariant();
            if (part == "TEK" && extension == ".SET")
            {
                if (!used.Add("settings")) throw new InvalidDataException("Birden fazla cihaz ayarı dosyası var.");
                settings = SettingsCodec.Decode(ReadText(path, 524288));
            }
            else if (part == "TEK" && extension is ".BMP" or ".RLE" or ".PCX" or ".PNG" or ".JPG" or ".JPEG" or ".TIF" or ".TIFF")
            {
                if (!used.Add("screen")) throw new InvalidDataException("Birden fazla ekran çıktısı var.");
                if (new FileInfo(path).Length > 32_000_000) throw new InvalidDataException("Ekran çıktısı çok büyük.");
                screen = File.ReadAllBytes(path);
            }
            else if (part != "TEK" && extension == ".CSV")
            {
                if (!used.Add(part)) throw new InvalidDataException("Tekrarlanan kanal dosyası var.");
                string source = part switch { "MTH" => "MATH", "RFA" => "REFA", "RFB" => "REFB", _ => part };
                string text = ReadText(path, 16_000_000);
                var wave = text.TrimStart('\uFEFF', '"').StartsWith("Record Length", StringComparison.OrdinalIgnoreCase)
                    ? WaveTable.Read(text).Single()
                    : ReferenceTable.Read(text, 1, 2, "s", "?", source, 2500);
                waves.Add(wave with { Source = source, Instrument = origin, Preamble = "CF · " + Path.GetFileName(path) + " · " + wave.Preamble });
            }
        }
        if (waves.Count == 0 && screen is null && settings.Length == 0)
            throw new InvalidDataException("Klasörde desteklenen dalga, ekran veya ayar dosyası yok.");
        return new(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), "", waves.ToArray(), [], null, origin,
            screen, origin, null, settings, "TPS2012B · " + origin, origin, null);
    }

    private static string ReadText(string path, int limit)
    {
        if (new FileInfo(path).Length > limit) throw new InvalidDataException("CompactFlash dosyası çok büyük.");
        return File.ReadAllText(path);
    }
}

public static class ReferenceTable
{
    public static Waveform Read(string text, int timeColumn, int valueColumn, string timeUnit, string valueUnit, string label,
        int maxSamples = 1_000_000)
    {
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        return Read(reader, timeColumn, valueColumn, timeUnit, valueUnit, label, maxSamples);
    }

    public static Waveform ReadFile(string path, int timeColumn, int valueColumn, string timeUnit, string valueUnit)
    {
        using var reader = File.OpenText(path);
        return Read(reader, timeColumn, valueColumn, timeUnit, valueUnit, Path.GetFileName(path), 1_000_000);
    }

    private static Waveform Read(TextReader reader, int timeColumn, int valueColumn, string timeUnit, string valueUnit,
        string label, int maxSamples)
    {
        if (timeColumn < 1 || valueColumn < 1 || timeColumn == valueColumn ||
            timeUnit is not ("s" or "ms" or "µs" or "ns") || valueUnit is not ("V" or "mV" or "A" or "mA" or "?"))
            throw new InvalidDataException("Referans sütunlarını ve birimlerini kontrol edin.");
        double xScale = timeUnit switch { "ms" => 1e-3, "µs" => 1e-6, "ns" => 1e-9, _ => 1 };
        double yScale = valueUnit is "mV" or "mA" ? 1e-3 : 1;
        List<double> x = [], y = [];
        string? line;
        bool first = true;
        char delimiter = ',';
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            if (first) delimiter = line.Contains('\t') ? '\t' : line.Contains(';') ? ';' : ',';
            var fields = Waveform.SplitQuoted(line, delimiter);
            if (fields.Count < Math.Max(timeColumn, valueColumn))
                throw new InvalidDataException("Referans dosyasında seçilen sütun yok.");
            string tx = fields[timeColumn - 1].Trim().Trim('"'), ty = fields[valueColumn - 1].Trim().Trim('"');
            if (delimiter != ',') { tx = tx.Replace(',', '.'); ty = ty.Replace(',', '.'); }
            bool hasTime = double.TryParse(tx, NumberStyles.Float, CultureInfo.InvariantCulture, out double time);
            bool hasValue = double.TryParse(ty, NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
            if (first && !hasTime && !hasValue) { first = false; continue; }
            first = false;
            time *= xScale; value *= yScale;
            if (!hasTime || !hasValue || !double.IsFinite(time) || !double.IsFinite(value) || (x.Count > 0 && time <= x[^1]))
                throw new InvalidDataException("Referans değerleri sayısal ve zaman artan olmalı. LTspice için yalnız bir koşuyu dışa aktarın.");
            if (x.Count >= maxSamples) throw new InvalidDataException($"Dosya {maxSamples:N0} örnek sınırını aşıyor.");
            x.Add(time); y.Add(value);
        }
        if (x.Count < 2) throw new InvalidDataException("Referans için en az iki örnek gerekir.");
        return new(label, x.ToArray(), y.ToArray(), "s", yScale == 1 ? valueUnit : valueUnit[1..], "CSV/TXT · seçilen sütunlar", "Referans dosyası");
    }
}
