using System.IO;
using System.Text.Json;
namespace ScopeDesk;

public sealed class Preferences
{
    public string Port { get; set; } = "";
    public int Baud { get; set; } = 9600;
    public int Flow { get; set; }
    public int Parity { get; set; }
    public int Interval { get; set; } = 5;
    public int Timeout { get; set; } = 300;
    public bool Compressed { get; set; } = true;
    public string FastFormat { get; set; } = "RLE";
    public int CaptureProfileVersion { get; set; }
    public bool AutoSave { get; set; }
    public string Folder { get; set; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Kayitlar"));
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KFKScope", "preferences.json");
    public static Preferences Load()
    {
        try {
            // Read old preferences on first launch; subsequent saves use the new app name.
            string path = File.Exists(FilePath) ? FilePath : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScopeDesk", "preferences.json");
            var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new();
            p.Interval = Math.Clamp(p.Interval, 0, 120); p.Timeout = Math.Clamp(p.Timeout, 30, 1200);
            if (p.CaptureProfileVersion < 1) { p.Compressed = true; p.CaptureProfileVersion = 1; }
            if (p.FastFormat is not ("RLE" or "PCX")) p.FastFormat = "RLE";
            p.Flow = Math.Clamp(p.Flow, 0, 1); p.Parity = Math.Clamp(p.Parity, 0, 2);
            if (!new[] { 300, 600, 1200, 2400, 4800, 9600, 19200 }.Contains(p.Baud)) p.Baud = 9600;
            if (string.IsNullOrWhiteSpace(p.Folder)) p.Folder = new Preferences().Folder;
            return p;
        } catch { return new(); }
    }
    public void Save()
    {
        CaptureProfileVersion = 1;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
