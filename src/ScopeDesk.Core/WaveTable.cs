using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ScopeDesk.Core;

public static class WaveTable
{
    public static string Write(IReadOnlyList<Waveform> waves, char delimiter = ',', CultureInfo? numberCulture = null)
    {
        if (waves.Count is < 1 or > 5 || delimiter is not (',' or '\t')) throw new ArgumentException("Geçersiz tablo seçimi.");
        var output = new StringBuilder(); numberCulture ??= CultureInfo.InvariantCulture;
        if (waves.Any(w => w.Instrument.StartsWith("DEMO"))) output.Append("# DEMO - sentetik veri; gercek olcum degildir\r\n");
        output.AppendJoin(delimiter, waves.SelectMany(w => new[] { $"{w.Source}_X_{w.XUnit}", $"{w.Source}_Y_{w.YUnit}" })).Append("\r\n");
        for (int i = 0; i < waves.Max(w => w.X.Length); i++)
        {
            output.AppendJoin(delimiter, waves.SelectMany(w => i < w.X.Length
                ? new[] { w.X[i].ToString("R", numberCulture), w.Y[i].ToString("R", numberCulture) }
                : new[] { "", "" })).Append("\r\n");
        }
        return output.ToString();
    }
    public static List<Waveform> Read(string text)
    {
        if (text.Length > 16_000_000) throw new InvalidDataException("Veri dosyası çok büyük.");
        text = text.TrimStart('\uFEFF');
        using var reader = new StringReader(text);
        string? header = reader.ReadLine(); bool demo = header?.StartsWith("# DEMO") == true;
        if (demo) header = reader.ReadLine();
        if (header == "source,index,x,y,x_unit,y_unit") return WaveCsv.Read(text);
        if (header == null) throw new InvalidDataException("Veri dosyası boş.");
        char delimiter = header.Contains('\t') ? '\t' : ',';
        if (header.TrimStart('"').StartsWith("Record Length", StringComparison.OrdinalIgnoreCase)) return ReadTek(text, delimiter);
        var names = header.Split(delimiter);
        if (names.Length is < 2 or > 10 || names.Length % 2 != 0) throw new InvalidDataException("CSV/TXT sütunları tanınmadı.");
        var columns = new List<(string Source, string XUnit, string YUnit, List<double> X, List<double> Y)>();
        for (int i = 0; i < names.Length; i += 2)
        {
            var x = Regex.Match(names[i], @"^([A-Za-z0-9]+)_X_([A-Za-z]{1,8})$");
            var y = Regex.Match(names[i+1], @"^([A-Za-z0-9]+)_Y_([A-Za-z]{1,8}|\?)$");
            if (!x.Success || !y.Success || x.Groups[1].Value != y.Groups[1].Value) throw new InvalidDataException("Eşleşmeyen zaman/değer sütunları.");
            columns.Add((x.Groups[1].Value, x.Groups[2].Value, y.Groups[2].Value, [], []));
        }
        if (columns.Select(c => c.Source).Distinct().Count() != columns.Count) throw new InvalidDataException("Tekrarlanan kanal adı.");
        var ended = new bool[columns.Count]; string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split(delimiter);
            if (fields.Length != names.Length) throw new InvalidDataException("Eksik veri sütunu.");
            for (int i = 0; i < columns.Count; i++)
            {
                var c = columns[i]; string sx = fields[i*2], sy = fields[i*2+1];
                if (sx.Length == 0 && sy.Length == 0) { ended[i] = true; continue; }
                if (ended[i]) throw new InvalidDataException("Kanal örnekleri arasında boşluk var.");
                Add(c.X, c.Y, Parse(sx), Parse(sy));
            }
        }
        if (columns.Any(c => c.X.Count == 0)) throw new InvalidDataException("Boş kanal.");
        return columns.Select(c => new Waveform(c.Source,c.X.ToArray(),c.Y.ToArray(),c.XUnit,c.YUnit,"CSV/TXT",demo ? "DEMO · dosyadan" : "Dosyadan")).ToList();
    }
    private static List<Waveform> ReadTek(string text, char delimiter)
    {
        var metadata = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); var x = new List<double>(); var y = new List<double>();
        using var reader = new StringReader(text); string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var fields = Waveform.SplitQuoted(line, delimiter).Select(f => f.Trim('"').Trim()).ToArray();
            while(fields.Length > 2 && fields[^1].Length == 0) fields = fields[..^1];
            if (fields.Length > 5) throw new InvalidDataException("Bu eski dosya birden fazla sütun grubu içeriyor. OpenChoice'ta kanal başına ayrı CSV olarak kaydedip açın.");
            if (fields.Length >= 2 && fields[0].Length > 0 && !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) metadata[fields[0]] = fields[1];
            // Tek/OpenChoice records put metadata on the left and calibrated X/Y samples in the last two columns.
            if (fields.Length >= 4 && double.TryParse(fields[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double tx)
                && double.TryParse(fields[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double ty)) Add(x,y,tx,ty);
        }
        if (x.Count == 0) throw new InvalidDataException("Tek CSV/TXT dosyasında kalibre edilmiş X/Y sütunları bulunamadı.");
        if (metadata.TryGetValue("Record Length", out string? count) && int.TryParse(count, out int n) && n != x.Count) throw new InvalidDataException("Tek dosyasının örnek sayısı eksik.");
        string source = metadata.GetValueOrDefault("Source", "CH1");
        if (!Regex.IsMatch(source, @"^[A-Za-z0-9]{1,16}$")) source = "CH1";
        string xu = metadata.GetValueOrDefault("Horizontal Units","s"), yu = metadata.GetValueOrDefault("Vertical Units","V");
        if (xu.Length is < 1 or > 8 || yu.Length is < 1 or > 8) throw new InvalidDataException("Geçersiz eksen birimi.");
        return [new(source,x.ToArray(),y.ToArray(),xu,yu,"Tek CSV/TXT", "İçe aktarılan eski kayıt", metadata.GetValueOrDefault("Pt Fmt","Y"))];
    }
    private static double Parse(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static void Add(List<double> x, List<double> y, double tx, double ty)
    {
        if (!double.IsFinite(tx) || !double.IsFinite(ty) || (x.Count > 0 && tx < x[^1]) || x.Count >= 2500)
            throw new InvalidDataException("Geçersiz örnek veya TPS2012B'nin 2500 örnek sınırı aşıldı.");
        x.Add(tx); y.Add(ty);
    }
}
