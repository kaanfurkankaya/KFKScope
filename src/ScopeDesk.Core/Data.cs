using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScopeDesk.Core;

public record Waveform(string Source, double[] X, double[] Y, string XUnit, string YUnit, string Preamble, string Instrument, string Format = "Y")
{
    public static List<string> SplitQuoted(string text, char separator)
    {
        var result = new List<string>(); var part = new StringBuilder(); bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { part.Append("\"\""); i++; continue; }
                quoted = !quoted;
            }
            if (c == separator && !quoted) { result.Add(part.ToString().Trim()); part.Clear(); }
            else part.Append(c);
        }
        if (quoted) throw new InvalidDataException("Kapanmamış tırnak.");
        result.Add(part.ToString().Trim()); return result;
    }
    public static Waveform Decode(string source, string preamble, byte[] raw, string instrument)
    {
        var p = SplitQuoted(preamble, ';');
        if (p.Count < 16) throw new InvalidDataException("Dalga ön bilgisi eksik.");
        double Num(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
        if (p[0] != "1" || !p[3].Equals("RI", StringComparison.OrdinalIgnoreCase) || raw.Length is < 1 or > 2500 || raw.Length != (int)Num(5))
            throw new InvalidDataException("Dalga boyutu veya kodlaması beklenenden farklı.");
        bool envelope = p[7].Equals("ENV", StringComparison.OrdinalIgnoreCase);
        if (p[7] != "Y" && !envelope) throw new InvalidDataException("Desteklenmeyen dalga biçimi.");
        if (envelope && raw.Length % 2 != 0) throw new InvalidDataException("Zarf örnek çifti eksik.");
        var x = new double[raw.Length]; var y = new double[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            // ENV transfers alternating min/max samples at a shared time coordinate.
            double point = envelope ? 2 * (i / 2) : i;
            x[i] = Num(10) + (point - Num(9)) * Num(8);
            y[i] = (unchecked((sbyte)raw[i]) - Num(14)) * Num(12) + Num(13);
            if (!double.IsFinite(x[i]) || !double.IsFinite(y[i])) throw new InvalidDataException("Geçersiz örnek değeri.");
        }
        return new(source, x, y, p[11].Trim('"'), p[15].Trim('"'), preamble, instrument, p[7]);
    }
}

public static class WaveCsv
{
    // Long-form CSV supports independently scaled channels and reference/math units.
    public static string Write(IReadOnlyList<Waveform> waves)
    {
        var b = new StringBuilder();
        if (waves.Any(w => w.Instrument.StartsWith("DEMO"))) b.Append("# DEMO - sentetik veri; gercek olcum degildir\r\n");
        b.Append("source,index,x,y,x_unit,y_unit\r\n");
        foreach (var w in waves)
            for (int i = 0; i < w.X.Length; i++)
                b.Append(w.Source).Append(',').Append(i).Append(',').Append(w.X[i].ToString("R", CultureInfo.InvariantCulture)).Append(',')
                 .Append(w.Y[i].ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(w.XUnit).Append(',').Append(w.YUnit).Append("\r\n");
        return b.ToString();
    }
    public static List<Waveform> Read(string text)
    {
        if (text.Length > 16_000_000) throw new InvalidDataException("CSV çok büyük.");
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        string? header = reader.ReadLine(); bool demo = header?.StartsWith("# DEMO") == true;
        if (demo) header = reader.ReadLine();
        if (header != "source,index,x,y,x_unit,y_unit") throw new InvalidDataException("Bu dosya ScopeDesk CSV biçiminde değil. Beklenen: source,index,x,y,x_unit,y_unit");
        var rows = new Dictionary<string, List<(double x, double y, string xu, string yu)>>();
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var p = line.Split(',');
            if (p.Length != 6 || !Regex.IsMatch(p[0], "^[A-Za-z0-9_]{1,16}$")) throw new InvalidDataException("Geçersiz CSV satırı.");
            if (!rows.TryGetValue(p[0], out var list)) rows[p[0]] = list = [];
            if (!int.TryParse(p[1], out int index) || index != list.Count) throw new InvalidDataException("Örnek sırası hatalı.");
            double x = double.Parse(p[2], CultureInfo.InvariantCulture), y = double.Parse(p[3], CultureInfo.InvariantCulture);
            if (!double.IsFinite(x) || !double.IsFinite(y) || p[4].Length > 8 || p[5].Length > 8) throw new InvalidDataException("Geçersiz birim veya değer.");
            if (list.Count > 0 && (list[0].xu != p[4] || list[0].yu != p[5] || x < list[^1].x)) throw new InvalidDataException("Tutarsız CSV birimi veya zaman sırası.");
            list.Add((x, y, p[4], p[5]));
            if (list.Count > 2500 || rows.Count > 5) throw new InvalidDataException("TPS2012B sınırı aşıldı: kanal başına 2500 örnek, en fazla 5 kaynak.");
        }
        if (rows.Count == 0) throw new InvalidDataException("CSV boş.");
        return rows.Select(k => new Waveform(k.Key, k.Value.Select(v => v.x).ToArray(), k.Value.Select(v => v.y).ToArray(), k.Value[0].xu, k.Value[0].yu, "CSV", demo ? "DEMO · CSV" : "Dosyadan")).ToList();
    }
}

public record SetupFile(string Format, string Model, string Identity, DateTimeOffset SavedAt, string Commands);
public static class SettingsCodec
{
    public static string Encode(string commands, string identity) => JsonSerializer.Serialize(new SetupFile("ScopeDesk.Setup.v1", "TPS2012B", identity, DateTimeOffset.Now, commands), new JsonSerializerOptions { WriteIndented = true });
    public static string Decode(string text)
    {
        text = text.TrimStart('\uFEFF').Trim();
        if (text.StartsWith('{'))
        {
            var setup = JsonSerializer.Deserialize<SetupFile>(text) ?? throw new InvalidDataException("Ayar dosyası boş.");
            if (setup.Format != "ScopeDesk.Setup.v1" || setup.Model != "TPS2012B") throw new InvalidDataException("Ayar dosyasının modeli/biçimi uyumsuz.");
            text = setup.Commands;
        }
        Validate(text); return text;
    }
    public static void Validate(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 262144 || text.Any(c => c < 32 || c > 126))
            throw new InvalidDataException("Tek satırlı ASCII SET? komutları gerekli.");
        bool quoted = false;
        foreach (char c in text) { if (c == '"') quoted = !quoted; if (!quoted && c == '?') throw new InvalidDataException("Ayar dosyasında sorgu bulunamaz."); }
        var parts = Waveform.SplitQuoted(text, ';');
        if (parts.Count < 2) throw new InvalidDataException("SET? ayar dosyası bekleniyor.");
        foreach (string part in parts.Where(p => p.Length > 0))
        {
            var root = part.TrimStart(':').Split(' ', 2)[0].Split(':')[0];
            if (!Regex.IsMatch(root, "^[A-Za-z][A-Za-z0-9_]*$") && !new[] { "*ESE", "*SRE", "*PSC", "*DDT" }.Contains(root.ToUpperInvariant()))
                throw new InvalidDataException("Geçersiz ayar komutu: " + root);
            if (Regex.IsMatch(root, "^(FILE|CAL|DIAG|FACT|HARDCOPY$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                (root.StartsWith("FILE", StringComparison.OrdinalIgnoreCase) || root.StartsWith("CAL", StringComparison.OrdinalIgnoreCase) || root.StartsWith("DIAG", StringComparison.OrdinalIgnoreCase) || root.StartsWith("FACT", StringComparison.OrdinalIgnoreCase) || !part.Contains(':', StringComparison.Ordinal)))
                throw new InvalidDataException("Bu işlem ayar dosyasıyla gönderilemez: " + root);
        }
    }
}
