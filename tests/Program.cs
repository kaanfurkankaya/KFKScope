using System.Text;
using ScopeDesk.Core;

int count = 0;
void Test(string name, Action test) { test(); count++; Console.WriteLine("PASS " + name); }
void Equal<T>(T a, T b) { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"Expected {b}; got {a}"); }
void Close(double a, double b) { if (Math.Abs(a - b) > 1e-12) throw new Exception($"Expected {b:R}; got {a:R}"); }
void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
byte[] Bmp()
{
    var b = new byte[70]; b[0] = 66; b[1] = 77; BitConverter.GetBytes(b.Length).CopyTo(b, 2); b[10] = 54; b[14] = 40; b[18] = 2; b[22] = 2; b[26] = 1; b[28] = 24;
    b[55] = 10; b[56] = 13; b[59] = 255; return b;
}
string Preamble(int n, string format = "Y") => $"1;8;BIN;RI;MSB;{n};\"CH1; DC coupling\";{format};1.0E-6;2;3.0E-3;\"s\";0.02;0.5;10;\"V\"";

Test("fragmented IEEE block preserves CR LF NUL and signed bytes", () => {
    using var w = new FakeWire(Encoding.ASCII.GetBytes("\r\n#16").Concat(new byte[] { 0, 10, 13, 17, 128, 255 }).ToArray(), 1);
    var data = new WireReader(w, default, TimeSpan.FromSeconds(1)).Block(); Equal(Convert.ToHexString(data), "000A0D1180FF");
});
Test("raw BMP uses file length instead of terminator", () => { using var w = new FakeWire(Bmp(), 3); var b = new WireReader(w, default, TimeSpan.FromSeconds(1)).Bitmap(); Equal(b.Length, 70); Equal(b[55], (byte)10); });
Test("IEEE wrapped BMP", () => { using var w = new FakeWire(Encoding.ASCII.GetBytes("#270").Concat(Bmp()).ToArray(), 2); Equal(new WireReader(w, default, TimeSpan.FromSeconds(1)).Bitmap().Length, 70); });
Test("partial image rejected", () => { using var w = new FakeWire(Bmp()[..60]); Throws<EndOfStreamException>(() => new WireReader(w, default, TimeSpan.FromSeconds(1)).Bitmap()); });
Test("malformed block rejected", () => { using var w = new FakeWire("#0abc"); Throws<InvalidDataException>(() => new WireReader(w, default, TimeSpan.FromSeconds(1)).Block()); });
Test("oversize block rejected", () => { using var w = new FakeWire("#79999999"); Throws<InvalidDataException>(() => new WireReader(w, default, TimeSpan.FromSeconds(1)).Block()); });
Test("cancel checked before IO", () => { using var cts = new CancellationTokenSource(); cts.Cancel(); using var w = new FakeWire("#11a"); Throws<OperationCanceledException>(() => new WireReader(w, cts.Token, TimeSpan.FromSeconds(1)).Block()); });
Test("LF CR CRLF LFCR text delimiters", () => { using var w = new FakeWire("\n\r1\r\n2\n\r3\r4\n"); var reader = new WireReader(w, default, TimeSpan.FromSeconds(1)); Equal(reader.Line(), "1"); Equal(reader.Line(), "2"); Equal(reader.Line(), "3"); Equal(reader.Line(), "4"); });
Test("signed samples and independent XZERO / PT_OFF calibration", () => {
    var w = Waveform.Decode("CH1", Preamble(3), [0, 128, 255], "test");
    Close(w.X[0], .003 - .000002); Close(w.X[2], .003); Close(w.Y[0], .3); Close(w.Y[1], -2.26); Close(w.Y[2], .28); Equal(w.YUnit, "V");
});
Test("peak detect paired time coordinates", () => {
    var w = Waveform.Decode("CH1", Preamble(4, "ENV"), [0, 2, 3, 4], "test");
    Close(w.X[0], w.X[1]); Close(w.X[2] - w.X[0], 2e-6); Equal(w.Format, "ENV");
});
Test("preamble count mismatch rejected", () => Throws<InvalidDataException>(() => Waveform.Decode("CH1", Preamble(5), [0,1,2], "test")));
Test("CSV roundtrip preserves channel axes", () => {
    var a = Waveform.Decode("CH1", Preamble(3), [0, 128, 255], "test");
    var b = a with { Source = "CH2", Y = [1,2,3] };
    var parsed = WaveCsv.Read(WaveCsv.Write([a,b])); Equal(parsed.Count, 2); Close(parsed[0].X[0], a.X[0]); Close(parsed[1].Y[2], 3);
});
Test("invalid CSV rejected without old data mutation", () => Throws<InvalidDataException>(() => WaveCsv.Read("source,index,x,y,x_unit,y_unit\nCH1,0,NaN,1,s,V")));
Test("setup JSON and raw SET? roundtrip with quoted semicolon", () => {
    const string s = ":ACQUIRE:STATE 1;MODE SAMPLE;:HARDCOPY:FORMAT RLE;PORT RS232;:MATH:DEFINE \"CH1; CH2?\"";
    Equal(SettingsCodec.Decode(SettingsCodec.Encode(s, "test")), s); Equal(SettingsCodec.Decode(s), s);
});
Test("wrong setup model rejected", () => Throws<InvalidDataException>(() => SettingsCodec.Decode(SettingsCodec.Encode(":CH1:SCALE 1;:HEADER 0", "test").Replace("TPS2012B", "TPS2024B"))));
Test("setup queries rejected", () => Throws<InvalidDataException>(() => SettingsCodec.Validate(":CH1:SCALE?;:HEADER 0")));
Test("setup calibration commands rejected", () => Throws<InvalidDataException>(() => SettingsCodec.Validate(":CALIBRATE:FACTORY;:HEADER 0")));
Test("capture configures RS232 RLE and restores previous printer state", () => {
    using var wire = new FakeWire();
    wire.Replies["HARDCOPY:FORMAT?"] = "BMP"; wire.Replies["HARDCOPY:PORT?"] = "CENTRONICS"; wire.Replies["HARDCOPY:INKSAVER?"] = "1"; wire.Replies["HARDCOPY:LAYOUT?"] = "LANDSCAPE"; wire.Replies["*ESR?"] = "0";
    wire.Binary["HARDCOPY START"] = Bmp(); using var scope = new ScopeSession(wire); Equal(scope.Capture(false, true, 30, default).Length, 70);
    Equal(wire.Commands.Contains("HARDCOPY:FORMAT RLE"), true); Equal(wire.Commands.Contains("HARDCOPY:LAYOUT PORTRAIT"),true); Equal(wire.Commands[^3], "HARDCOPY:PORT CENTRONICS"); Equal(wire.Commands[^2], "HARDCOPY:INKSAVER 1"); Equal(wire.Commands[^1],"HARDCOPY:LAYOUT LANDSCAPE");
});
Test("wrong instrument identity rejected", () => { using var wire = new FakeWire(); wire.Replies["*IDN?"] = "OTHER,MODEL"; using var s = new ScopeSession(wire); Throws<InvalidDataException>(() => s.Identify(default)); });
Test("two-channel transaction freezes acquisition and restores transfer setup", () => {
    using var wire = new FakeWire();
    foreach (var (q,a) in new[] { ("ACQUIRE:STATE?","1"),("DATA:SOURCE?","CH2"),("DATA:ENCDG?","ASCII"),("DATA:WIDTH?","2"),("DATA:START?","10"),("DATA:STOP?","100"),("SELECT:CH1?","1"),("SELECT:CH2?","1"),("WFMPRE?",Preamble(3)),("*ESR?","0") }) wire.Replies[q] = a;
    wire.Binary["CURVE?"] = Encoding.ASCII.GetBytes("#13").Concat(new byte[] { 0, 128, 255 }).ToArray();
    using var s = new ScopeSession(wire); var w = s.CaptureWaves(["CH1","CH2"], default); Equal(w.Count, 2);
    Equal(wire.Commands.Contains("ACQUIRE:STATE STOP"), true); Equal(wire.Commands[^1], "ACQUIRE:STATE 1"); Equal(wire.Commands.Contains("DATA:START 10"), true); Equal(wire.Commands.Contains("DATA:ENCDG ASCII"), true);
});
Test("rejected settings are reported using ESR and event queue", () => {
    using var wire = new FakeWire(); wire.Replies["*OPC?"] = "1"; wire.Replies["*ESR?"] = "32"; wire.Replies["ALLEV?"] = "100,\"Command error\"";
    using var s = new ScopeSession(wire); Throws<InvalidOperationException>(() => s.ApplySettings(":CH1:SCALE 1;:HEADER 0", default));
});
Test("school VISA ASRL alias maps to COM without VISA service", () => { Equal(ConnectionProfile.NormalizePort("asrl3::instr"),"COM3"); Equal(ConnectionProfile.NormalizePort("com12"),"COM12"); Throws<ArgumentException>(()=>ConnectionProfile.NormalizePort("TCPIP::host")); });
Test("serial discovery changes profile, closes rejected devices and never resets them", () => {
    var opened = new List<FakeWire>(); var profiles = ConnectionProfile.Candidates(["COM3"],9600,System.IO.Ports.Handshake.RequestToSend,System.IO.Ports.Parity.None).ToArray();
    var found = ScopeDiscovery.Find(profiles,p=> { var w=new FakeWire(); opened.Add(w); w.Replies["*IDN?"]=opened.Count==1 ? "OTHER,DEVICE" : "TEKTRONIX,TPS 2012B,0,FV:V10.00"; return w; },default);
    Equal(found.Profile.Flow,System.IO.Ports.Handshake.None); Equal(opened[0].Disposed,true); Equal(opened[1].Disposed,false);
    Equal(opened.SelectMany(w=>w.Commands).Any(c=>c.Contains("HARDCOPY") || c.Contains("*RST")),false); found.Session.Dispose();
});
Test("discovery cancellation disposes the current port", () => {
    using var cts=new CancellationTokenSource(); var w=new FakeWire();
    Throws<OperationCanceledException>(()=>ScopeDiscovery.Find([new("COM3",9600,System.IO.Ports.Handshake.None,System.IO.Ports.Parity.None)],p=>{cts.Cancel();return w;},cts.Token)); Equal(w.Disposed,true);
});
Test("DCL acknowledgement does not hide instrument identity", () => {
    using var w=new FakeWire(); w.Replies["*IDN?"]="DCL\r\nTEKTRONIX,TPS 2012B,0,FV:V10.00"; using var s=new ScopeSession(w); Equal(s.Identify(default).Contains("TPS 2012B"),true);
});
Test("canonical old OpenChoice LRN settings and verbose restoration", () => {
    using var w=new FakeWire(); w.Replies["VERBOSE?"]="0"; w.Replies["*LRN?"]=":CH1:SCALE 1;:HEADER 1"; using var s=new ScopeSession(w);
    Equal(s.GetSettings(default),":CH1:SCALE 1;:HEADER 1"); Equal(w.Commands.Contains("HEADER ON"),true); Equal(w.Commands[^2],"HEADER OFF"); Equal(w.Commands[^1],"VERBOSE 0");
});
Test("inactive channels are omitted from source selection", () => {
    using var w=new FakeWire(); foreach(string source in new[]{"CH1","CH2","MATH","REFA","REFB"}) w.Replies["SELECT:"+source+"?"]=source=="CH1"?"1":"0";
    using var s=new ScopeSession(w); Equal(string.Join(',',s.GetActiveSources(default)),"CH1");
});
Test("wide CSV keeps independent axes and uneven record lengths", () => {
    var a=Waveform.Decode("CH1",Preamble(3),[0,128,255],"test"); var b=a with {Source="CH2",X=[1,2],Y=[3,4],YUnit="A"};
    var parsed=WaveTable.Read(WaveTable.Write([a,b])); Equal(parsed.Count,2); Equal(parsed[1].X.Length,2); Equal(parsed[1].YUnit,"A"); Close(parsed[1].Y[1],4);
});
Test("tab delimited data roundtrip and demo provenance", () => {
    var a=Waveform.Decode("CH1",Preamble(3),[0,128,255],"DEMO"); var parsed=WaveTable.Read(WaveTable.Write([a],'\t'));
    Equal(parsed[0].Instrument.StartsWith("DEMO"),true); Close(parsed[0].X[2],a.X[2]);
});
Test("legacy Tek metadata CSV reads calibrated samples and units", () => {
    var parsed=WaveTable.Read("\"Record Length\",3,,0,1.2\nSample Interval,0.001,,0.001,2.3\nVertical Units,A,,0.002,3.4\nHorizontal Units,s\nSource,CH2\n");
    Equal(parsed[0].Source,"CH2"); Equal(parsed[0].YUnit,"A"); Close(parsed[0].Y[2],3.4);
});
Test("legacy truncated metadata CSV is rejected", () => Throws<InvalidDataException>(()=>WaveTable.Read("Record Length,2500,,0,1\n")));
Test("wide CSV rejects channel gaps and duplicate sources", () => {
    Throws<InvalidDataException>(()=>WaveTable.Read("CH1_X_s,CH1_Y_V\n0,1\n,\n2,3\n"));
    Throws<InvalidDataException>(()=>WaveTable.Read("CH1_X_s,CH1_Y_V,CH1_X_s,CH1_Y_A\n0,1,0,2\n"));
});
Test("Turkish locale preserves technical port aliases and file command filtering", () => {
    var before=System.Globalization.CultureInfo.CurrentCulture;
    try {
        System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        Equal(ConnectionProfile.NormalizePort("asrl3::instr"),"COM3");
        Throws<InvalidDataException>(()=>SettingsCodec.Validate(":filesystem:delete x;:header 0"));
    } finally { System.Globalization.CultureInfo.CurrentCulture=before; }
});
Test("legacy multi-group CSV cannot silently drop channels", () => Throws<InvalidDataException>(()=>WaveTable.Read("Record Length,1,,0,1,Record Length,1,,0,2\n")));
Test("Excel clipboard respects Turkish decimal separator while CSV files remain invariant", () => {
    var w=new Waveform("CH1",[0.001,0.002],[1.25,2.5],"s","V","test","test");
    Equal(WaveTable.Write([w],'\t',System.Globalization.CultureInfo.GetCultureInfo("tr-TR")).Contains("0,001\t1,25"),true);
    Equal(WaveTable.Write([w]).Contains("0.001,1.25"),true);
});
Test("raw BMP progress excludes line endings and reports exact file bytes", () => {
    var progress = new List<TransferProgress>();
    using var wire = new FakeWire(Encoding.ASCII.GetBytes("\r\n").Concat(Bmp()).ToArray(), 3);
    new WireReader(wire,default,TimeSpan.FromSeconds(1),progress.Add).Bitmap();
    Equal(progress[0].TotalBytes,null); Equal(progress[^1].ReceivedBytes,70); Equal(progress[^1].TotalBytes,70); Equal(progress[^1].Percent,100);
    Equal(progress.First(p=>p.TotalBytes!=null).ReceivedBytes,14);
    Equal(progress.Where(p=>p.Percent!=null).Select(p=>p.Percent!.Value).SequenceEqual(progress.Where(p=>p.Percent!=null).Select(p=>p.Percent!.Value).Order()),true);
});
Test("IEEE BMP progress excludes block framing", () => {
    var progress = new List<TransferProgress>();
    using var wire = new FakeWire(Encoding.ASCII.GetBytes("\n#270").Concat(Bmp()).ToArray(),2);
    new WireReader(wire,default,TimeSpan.FromSeconds(1),progress.Add).Bitmap();
    Equal(progress.First(p=>p.TotalBytes!=null).ReceivedBytes,0); Equal(progress[^1].ReceivedBytes,70); Equal(progress[^1].Percent,100);
});
Test("truncated capture cannot report 100 percent", () => {
    var progress = new List<TransferProgress>(); using var wire = new FakeWire(Bmp()[..60],2);
    Throws<EndOfStreamException>(()=>new WireReader(wire,default,TimeSpan.FromSeconds(1),progress.Add).Bitmap());
    Equal(progress.Any(p=>p.Percent==100),false);
});
Test("cancel after bitmap header prevents transfer completion", () => {
    using var cts = new CancellationTokenSource(); using var wire = new FakeWire(Bmp(),2); var progress = new List<TransferProgress>();
    Throws<OperationCanceledException>(()=>new WireReader(wire,cts.Token,TimeSpan.FromSeconds(1),p=>{progress.Add(p);if(p.TotalBytes!=null)cts.Cancel();}).Bitmap());
    Equal(progress.Any(p=>p.Percent==100),false);
});
Test("progress throughput and ETA are based on bytes", () => {
    var p=new TransferProgress(500,1000,TimeSpan.FromSeconds(2)); Equal(p.Percent,50); Close(p.BytesPerSecond,250); Close(p.RemainingSeconds!.Value,2);
    Equal(new TransferProgress(0,null,TimeSpan.Zero).RemainingSeconds,null);
});
Test("19200 baud upgrade verifies actual device identity", () => {
    using var wire=new FakeBaudWire(); using var scope=new ScopeSession(wire);
    Equal(scope.EnableFastBaud(default),19200); Equal(wire.DeviceBaud,19200); Equal(wire.BaudRate,19200); Equal(scope.Identity.Contains("TPS 2012B"),true);
});
Test("baud upgrade keeps a verified old speed after rejected change", () => {
    using var wire=new FakeBaudWire { RejectChange=true }; using var scope=new ScopeSession(wire);
    Equal(scope.EnableFastBaud(default),9600); Equal(wire.BaudRate,9600); Equal(wire.DeviceBaud,9600); Equal(scope.Identity.Contains("TPS 2012B"),true);
});
Test("already fast link sends no baud commands", () => {
    using var wire=new FakeBaudWire(19200); using var scope=new ScopeSession(wire);
    Equal(scope.EnableFastBaud(default),19200); Equal(wire.Writes,0);
});
Test("cancelled baud change sends nothing", () => {
    using var cts=new CancellationTokenSource(); cts.Cancel(); using var wire=new FakeBaudWire(); using var scope=new ScopeSession(wire);
    Throws<OperationCanceledException>(()=>scope.EnableFastBaud(cts.Token)); Equal(wire.Writes,0);
});
byte[] PcxFixture() {
    using var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("ScopeDesk.Tests.Fixtures.TPS2012B.pcx")!;
    using var data=new MemoryStream();stream.CopyTo(data);return data.ToArray();
}
Test("real TPS2012B PCX raster matches independent Pillow decoder pixel for pixel", () => {
    var p=PcxCodec.Decode(PcxFixture());Equal(p.Width,320);Equal(p.Height,240);
    Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p.Bgra)),"8311B2BF8A46AF6AF373FA4492ECCADB3CE8305D2BE256DF5C15003583622ABC");
});
Test("PCX manufacturer LF is not stripped as a text line ending", () => {
    byte[] fixture=PcxFixture();using var wire=new FakeWire(fixture,3);
    Equal(Convert.ToHexString(new WireReader(wire,default,TimeSpan.FromSeconds(2)).Pcx()),Convert.ToHexString(fixture));
});
Test("PCX framing CRLF and raw bytes yield actual row progress and completion", () => {
    byte[] fixture=PcxFixture();using var wire=new FakeWire(new byte[]{13,10}.Concat(fixture).ToArray(),3);
    var progress=new List<TransferProgress>();var result=new WireReader(wire,default,TimeSpan.FromSeconds(2),progress.Add).Pcx();
    Equal(result.Length,fixture.Length);Equal(progress[^1].Percent,100);Equal(progress[^1].ReceivedBytes,fixture.Length);
    Equal(progress[^1].CompletedRows,240);Equal(progress[^1].TotalRows,240);
});
Test("IEEE wrapped PCX uses the precise file byte count", () => {
    byte[] fixture=PcxFixture();string length=fixture.Length.ToString();using var wire=new FakeWire(Encoding.ASCII.GetBytes("#"+length.Length+length).Concat(fixture).ToArray(),7);
    var progress=new List<TransferProgress>();new WireReader(wire,default,TimeSpan.FromSeconds(2),progress.Add).Pcx();
    Equal(progress[^1].Percent,100);Equal(progress[^1].TotalBytes,fixture.Length);
});
Test("truncated PCX palette never reports complete", () => {
    var progress=new List<TransferProgress>();using var wire=new FakeWire(PcxFixture()[..^10],7);
    Throws<EndOfStreamException>(()=>new WireReader(wire,default,TimeSpan.FromSeconds(2),progress.Add).Pcx());
    Equal(progress.Any(p=>p.Percent==100),false);Throws<InvalidDataException>(()=>PcxCodec.Decode(PcxFixture()[..^10]));
});
Test("malformed PCX zero run is rejected", () => {
    byte[] bad=PcxFixture();bad[128]=0xC0;Throws<InvalidDataException>(()=>PcxCodec.Decode(bad));
});
Test("PCX cannot write past its declared raster", () => {
    byte[] bad=PcxFixture();bad[8]=0;bad[9]=0;bad[10]=0;bad[11]=0;bad[66]=1;bad[67]=0;bad[128]=0xFF;
    Throws<InvalidDataException>(()=>PcxCodec.Decode(bad));
});
Test("PCX stride smaller than width is rejected before allocation", () => {
    byte[] bad=PcxFixture();bad[66]=1;bad[67]=0;Throws<InvalidDataException>(()=>PcxCodec.Decode(bad));
});
Test("unsupported PCX planes are rejected", () => {
    byte[] bad=PcxFixture();bad[65]=3;Throws<InvalidDataException>(()=>PcxCodec.Decode(bad));
});
Test("PCX stays at 99 percent until its palette arrives", () => {
    Equal(new TransferProgress(1000,null,TimeSpan.FromSeconds(1),240,240).Percent,99);
    Equal(new TransferProgress(1769,null,TimeSpan.FromSeconds(2),240,240,true).Percent,100);
});
FakeWire MeasurementWire()
{
    var wire = new FakeWire();
    foreach (var (query, response) in new[]
    {
        ("ACQUIRE:STATE?", "1"), ("DATA:SOURCE?", "CH2"), ("DATA:ENCDG?", "ASCII"), ("DATA:WIDTH?", "2"),
        ("DATA:START?", "10"), ("DATA:STOP?", "100"), ("SELECT:CH1?", "1"), ("WFMPRE?", Preamble(3)), ("*ESR?", "0"),
        ("VERBOSE?", "0"), ("*LRN?", ":CH1:PROBE 10;:TRIGGER:MAIN:MODE AUTO"), ("HARDCOPY:FORMAT?", "BMP"),
        ("HARDCOPY:PORT?", "CENTRONICS"), ("HARDCOPY:INKSAVER?", "0"), ("HARDCOPY:LAYOUT?", "LANDSCAPE")
    }) wire.Replies[query] = response;
    wire.Binary["CURVE?"] = Encoding.ASCII.GetBytes("#13").Concat(new byte[] { 0, 128, 255 }).ToArray();
    wire.Binary["HARDCOPY START"] = Bmp();
    return wire;
}
Test("numeric preview transfers one channel without stopping acquisition", () => {
    using var wire = MeasurementWire();
    using var scope = new ScopeSession(wire);
    var wave = scope.PreviewWave("CH1", default);
    Close(wave.Y[1], -2.26);
    Equal(wire.Commands.Any(command => command.StartsWith("ACQUIRE") || command.StartsWith("HARDCOPY")), false);
    Equal(wire.Commands.Count(command => command == "CURVE?"), 1);
    Equal(wire.Commands[^1], "DATA:STOP 100");
});
Test("snapshot reads settings then freezes the same capture for waveform and screenshot", () => {
    using var wire = MeasurementWire();
    using var scope = new ScopeSession(wire);
    var capture = scope.CaptureMeasurement(["CH1"], true, "BMP", 30, default);
    Equal(capture.Waves.Count, 1);
    Equal(capture.Screen.Length, 70);
    Equal(capture.Settings.Contains("PROBE 10"), true);
    Equal(wire.Commands.IndexOf("*LRN?") < wire.Commands.IndexOf("ACQUIRE:STATE STOP"), true);
    Equal(wire.Commands.IndexOf("ACQUIRE:STATE STOP") < wire.Commands.IndexOf("CURVE?"), true);
    Equal(wire.Commands.IndexOf("HARDCOPY START") > wire.Commands.IndexOf("CURVE?"), true);
    Equal(wire.Commands[^1], "ACQUIRE:STATE 1");
});
Test("pulse frequency, duty, RMS and interchannel delay use calibrated time", () => {
    double[] t = Enumerable.Range(0, 500).Select(i => i * .001).ToArray();
    double[] y = Enumerable.Range(0, 500).Select(i => (i % 100 is >= 10 and < 40) ? 5.0 : 0.0).ToArray();
    var wave = new Waveform("CH1", t, y, "s", "V", "", "test");
    var stats = WaveAnalysis.Measure(wave, t[0], t[^1]);
    Close(stats.PeakToPeak!.Value, 5);
    Close(stats.Frequency!.Value, 10);
    Close(stats.DutyCycle!.Value, 30);
    Close(WaveAnalysis.Delay(wave, wave with { X = t.Select(value => value + .002).ToArray() }, 0, .05)!.Value, .002);
    var ramp = wave with { X = [0, .5, 2], Y = [0, .5, 2] };
    Close(WaveAnalysis.Measure(ramp, 0, 2).Rms!.Value, Math.Sqrt(4.0 / 3));
    var envelope = WaveAnalysis.Measure(wave with { Format = "ENV" }, .005, .04);
    Close(envelope.PeakToPeak!.Value, 5);
    Equal(envelope.Rms, null);
    Equal(envelope.Frequency, null);
});
Test("reference import selects columns, normalizes units and aligns overlapping samples", () => {
    var reference = ReferenceTable.Read("Time\tV(out)\tV(in)\n0\t500\t8\n1\t1500\t9\n2\t2500\t10\n", 1, 2, "ms", "mV", "LTspice");
    var wave = new Waveform("CH1", [.001, .002, .003, .004], [1.5, 2.5, 3.5, 99], "s", "V", "", "test");
    var difference = WaveAnalysis.Compare(wave, reference, .001, 0, .005)!;
    Equal(difference.Count, 3);
    Close(difference.Peak, 1);
    Close(difference.Rms, 1);
    Equal(WaveAnalysis.Compare(wave with { YUnit = "A" }, reference, .001, 0, 1), null);
    Throws<InvalidDataException>(() => ReferenceTable.Read("0,3\n1,4\n0,5\n", 1, 2, "s", "V", "stepped"));
});
void WithFolder(Action<string> action)
{
    var folder = Directory.CreateTempSubdirectory("KFKScopeTest");
    // The OS creates this unique directory directly under the system temporary directory.
    try { action(folder.FullName); }
    finally
    {
        foreach (string path in Directory.EnumerateFiles(folder.FullName)) File.Delete(path);
        folder.Delete();
    }
}
Test("experiment file reopens labels, independent capture times, setup and screen", () => WithFolder(folder => {
    var wave = Waveform.Decode("CH1", Preamble(3), [1, 2, 3], "test");
    var time = new DateTimeOffset(2026, 12, 10, 11, 20, 0, TimeSpan.FromHours(3));
    var item = new Measurement("Ölçüm", "Not", [wave], new() { ["CH1"] = "Giriş" }, time, "Cihaz",
        Bmp(), "Ekran dosyası", null, ":CH1:PROBE 10;:HEADER 0", "TPS2012B", "Cihaz", time.AddSeconds(-2), ScreenNote: "Ekran notu");
    string path = Path.Combine(folder, "session.kfkscope");
    ExperimentFiles.Save(path, new("Deney", "Açıklama", [item]));
    var restored = ExperimentFiles.Read(path).Measurements.Single();
    Equal(restored.Labels["CH1"], "Giriş");
    Equal(restored.WaveTime, time);
    Equal(restored.ScreenTime, null);
    Equal(restored.ScreenNote, "Ekran notu");
    Equal(restored.Settings, item.Settings);
    Equal(restored.Screen!.SequenceEqual(item.Screen!), true);
    Close(restored.Waves[0].Y[1], wave.Y[1]);
    Throws<InvalidDataException>(() => ExperimentFiles.Save(path, new("Geçersiz", "", [item with { Settings = "garbage" }])));
    Equal(ExperimentFiles.Read(path).Title, "Deney");
}));
Test("CF Save All groups Tek metadata, raw time/value data, screenshot and safe setup", () => WithFolder(folder => {
    File.WriteAllText(Path.Combine(folder, "F0001CH1.CSV"), "Record Length,3,,0,1\nVertical Units,A,,0.001,2\nHorizontal Units,s,,0.002,3\n");
    File.WriteAllText(Path.Combine(folder, "F0001CH2.csv"), "0,7\n0.001,8\n0.002,9\n");
    File.WriteAllBytes(Path.Combine(folder, "F0001TEK.PCX"), PcxFixture());
    File.WriteAllText(Path.Combine(folder, "F0001TEK.SET"), ":CH1:PROBE 10;:HEADER 0");
    var item = CompactFlash.Read(folder);
    Equal(item.Waves.Length, 2);
    Equal(item.Waves[0].YUnit, "A");
    Equal(item.Waves[1].Source, "CH2");
    Equal(item.Waves[1].YUnit, "?");
    Equal(item.Screen!.Length, PcxFixture().Length);
    Equal(item.Settings, ":CH1:PROBE 10;:HEADER 0");
    Equal(item.WaveTime, null);
    File.WriteAllText(Path.Combine(folder, "F0002CH1.csv"), "0,1\n1,2");
    Throws<InvalidDataException>(() => CompactFlash.Read(folder));
}));
Test("CSV sidecar reattaches probe scaling metadata and rejects stale hashes", () => WithFolder(folder => {
    var wave = Waveform.Decode("CH2", Preamble(4, "ENV"), [0, 2, 3, 5], "TPS2012B");
    string path = Path.Combine(folder, "wave.csv");
    File.WriteAllText(path, WaveTable.Write([wave]));
    var description = new WaveDescription(wave.Source, wave.Preamble, wave.Instrument, wave.Format, wave.XUnit, wave.YUnit);
    var metadata = new WaveMetadata(null, DateTimeOffset.Now, false, "Not", [description], Sha256: WaveMetadata.Fingerprint(File.ReadAllBytes(path)));
    File.WriteAllText(Path.ChangeExtension(path, ".metadata.json"), System.Text.Json.JsonSerializer.Serialize(metadata));
    var (parsed, sidecar) = WaveMetadata.Read(path);
    Equal(sidecar!.Note, "Not");
    Equal(parsed[0].Format, "ENV");
    Equal(parsed[0].Preamble, wave.Preamble);
    File.AppendAllText(path, Environment.NewLine);
    Throws<InvalidDataException>(() => WaveMetadata.Read(path));
}));
Console.WriteLine($"{count} protocol/data tests passed. No physical instrument used by this test runner.");

sealed class FakeBaudWire(int initial = 9600) : IBaudWire
{
    private readonly FakeWire inner = new();
    public int BaudRate { get; private set; } = initial;
    public int DeviceBaud { get; private set; } = initial;
    public bool RejectChange { get; init; }
    public int Writes { get; private set; }
    public void ChangeBaudRate(int baud) => BaudRate=baud;
    public int Read(byte[] b,int o,int c) => BaudRate==DeviceBaud ? inner.Read(b,o,c) : 0;
    public void Write(byte[] bytes)
    {
        Writes++; if(BaudRate!=DeviceBaud) return;
        string command=Encoding.ASCII.GetString(bytes).Trim();
        if(command=="RS232:BAUD 19200") { if(!RejectChange)DeviceBaud=19200; return; }
        inner.Replies["*IDN?"]="TEKTRONIX,TPS 2012B,0,FV:V11.10"; inner.Write(bytes);
    }
    public void Dispose()=>inner.Dispose();
}

sealed class FakeWire : IWire
{
    private Queue<byte> buffer = new(); private readonly int fragment;
    public Dictionary<string,string> Replies { get; } = new();
    public Dictionary<string,byte[]> Binary { get; } = new();
    public List<string> Commands { get; } = new();
    public bool Disposed { get; private set; }
    public FakeWire(byte[]? bytes = null, int fragment = 7) { this.fragment = fragment; if (bytes != null) buffer = new(bytes); }
    public FakeWire(string text) : this(Encoding.ASCII.GetBytes(text)) { }
    public int Read(byte[] b, int o, int c) { if (buffer.Count == 0) return 0; int n = Math.Min(c, Math.Min(fragment, buffer.Count)); for (int i = 0; i < n; i++) b[o+i] = buffer.Dequeue(); return n; }
    public void Write(byte[] bytes) { var s = Encoding.ASCII.GetString(bytes).Trim(); Commands.Add(s); if (Replies.TryGetValue(s, out string? r)) foreach (byte b in Encoding.ASCII.GetBytes(r + "\r\n")) buffer.Enqueue(b); if (Binary.TryGetValue(s, out byte[]? raw)) foreach (byte b in raw) buffer.Enqueue(b); }
    public void Dispose() { Disposed = true; }
}
