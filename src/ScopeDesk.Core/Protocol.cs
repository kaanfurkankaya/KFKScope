using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace ScopeDesk.Core;

public interface IWire : IDisposable
{
    int Read(byte[] buffer, int offset, int count);
    void Write(byte[] data);
}

public interface IBaudWire : IWire
{
    int BaudRate { get; }
    void ChangeBaudRate(int baud);
}

public sealed record TransferProgress(int ReceivedBytes, int? TotalBytes, TimeSpan Elapsed,
    int? CompletedRows = null, int? TotalRows = null, bool Complete = false)
{
    public int? Percent => TotalBytes is > 0 ? (int)Math.Clamp((long)ReceivedBytes * 100 / TotalBytes.Value, 0, 100)
        : TotalRows is > 0 ? Complete ? 100 : (int)Math.Clamp((long)(CompletedRows ?? 0) * 100 / TotalRows.Value, 0, 99) : null;
    public double BytesPerSecond => Elapsed.TotalSeconds > 0 ? ReceivedBytes / Elapsed.TotalSeconds : 0;
    public double? RemainingSeconds => TotalBytes is > 0 && BytesPerSecond > 0
        ? Math.Max(0, TotalBytes.Value - ReceivedBytes) / BytesPerSecond
        : TotalRows is > 0 && CompletedRows is > 0 && Elapsed.TotalSeconds > 0
            ? Math.Max(0, TotalRows.Value - CompletedRows.Value) * Elapsed.TotalSeconds / CompletedRows.Value : null;
}

public sealed class SerialWire : IBaudWire
{
    private readonly SerialPort port;
    public SerialWire(string name, int baud, Handshake handshake, Parity parity, int writeTimeout = 30000)
    {
        port = new SerialPort(name, baud, parity, 8, StopBits.One)
        { Handshake = handshake, ReadTimeout = 200, WriteTimeout = writeTimeout,
          ReadBufferSize = 65536, DtrEnable = true };
        if (handshake != Handshake.RequestToSend) port.RtsEnable = true;
        try { port.Open(); } catch { port.Dispose(); throw; }
    }
    public void Reset()
    {
        // A previous interrupted hardcopy survives DCL; abort it before clearing.
        port.Write("HARDCOPY ABORT\n");
        port.BreakState = true;
        Thread.Sleep(150);
        port.BreakState = false;
        Thread.Sleep(250);
        port.DiscardInBuffer();
    }
    public int Read(byte[] b, int o, int c) => port.Read(b, o, c);
    public int BaudRate => port.BaudRate;
    public void ChangeBaudRate(int baud) { port.BaudRate = baud; port.DiscardInBuffer(); }
    public void UseTransferTimeout() => port.WriteTimeout = 30000;
    public void Write(byte[] data) => port.Write(data, 0, data.Length);
    public void Dispose() => port.Dispose();
}

public sealed class WireReader(IWire wire, CancellationToken token, TimeSpan timeout, Action<TransferProgress>? progress = null)
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private long lastData;
    private long lastProgress;
    private int total;
    private int payloadOffset;
    private int? payloadLength;
    private int? rows, completedRows;
    private bool complete;
    private void Report() => progress?.Invoke(new(Math.Max(0, total - payloadOffset), payloadLength, elapsed.Elapsed, completedRows, rows, complete));
    private void Expect(int length, int alreadyRead = 0)
    {
        if (length < 54 || length > 8_000_000) throw new InvalidDataException("BMP boyutu geçersiz.");
        payloadOffset = total - alreadyRead; payloadLength = length; Report();
    }
    public byte[] Exact(int count)
    {
        if (count < 0 || count > 8_000_000) throw new InvalidDataException("Geçersiz aktarım uzunluğu.");
        var result = new byte[count]; ReadInto(result, 0, count); return result;
    }
    private void ReadInto(byte[] result, int start, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > timeout || (total > 0 && elapsed.ElapsedMilliseconds - lastData > 15000))
                throw new TimeoutException("Cihaz aktarımı tamamlamadı. Baud, RTS/CTS ve kabloyu kontrol edin.");
            try
            {
                int n = wire.Read(result, start + offset, Math.Min(count - offset, 4096));
                if (n <= 0) throw new EndOfStreamException("Bağlantı kesildi.");
                offset += n; total += n; lastData = elapsed.ElapsedMilliseconds;
                if (payloadLength != null && (total - payloadOffset == payloadLength || lastData - lastProgress >= 150))
                { Report(); lastProgress = lastData; }
            }
            catch (TimeoutException) { if (elapsed.Elapsed > timeout) throw; }
        }
    }
    public string Line(int max = 262144)
    {
        using var data = new MemoryStream();
        while (data.Length < max)
        {
            byte b = Exact(1)[0];
            if (b is 10 or 13) { if (data.Length > 0) return Encoding.ASCII.GetString(data.ToArray()); }
            else data.WriteByte(b);
        }
        throw new InvalidDataException("Metin yanıtı çok uzun veya satır sonu eksik.");
    }
    public byte[] Block()
    {
        byte first;
        do { first = Exact(1)[0]; } while (first is 10 or 13);
        if (first != '#') throw new InvalidDataException("IEEE 488.2 veri bloğu alınamadı.");
        int digits = Exact(1)[0] - '0';
        if (digits is < 1 or > 7) throw new InvalidDataException("Geçersiz blok başlığı.");
        if (!int.TryParse(Encoding.ASCII.GetString(Exact(digits)), NumberStyles.None, CultureInfo.InvariantCulture, out int count))
            throw new InvalidDataException("Geçersiz blok uzunluğu.");
        return Exact(count);
    }
    public byte[] Bitmap()
    {
        Report();
        byte first;
        do { first = Exact(1)[0]; } while (first is 10 or 13);
        byte[] bytes;
        if (first == '#')
        {
            int digits = Exact(1)[0] - '0';
            if (digits is < 1 or > 7 || !int.TryParse(Encoding.ASCII.GetString(Exact(digits)), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                throw new InvalidDataException("Görüntü blok başlığı hatalı.");
            Expect(n); bytes = Exact(n);
        }
        else
        {
            var header = new byte[14]; header[0] = first; Exact(13).CopyTo(header, 1);
            if (header[0] != 'B' || header[1] != 'M') throw new InvalidDataException("BMP/RLE görüntüsü alınamadı. Bağlantıyı yenileyin veya BMP seçin.");
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(2));
            Expect(length, 14);
            bytes = new byte[length]; header.CopyTo(bytes, 0); ReadInto(bytes, 14, length - 14);
        }
        if (bytes.Length < 54 || bytes[0] != 'B' || bytes[1] != 'M' || BitConverter.ToInt32(bytes, 2) != bytes.Length)
            throw new InvalidDataException("Eksik veya bozuk BMP görüntüsü.");
        return bytes;
    }
    public byte[] Pcx()
        => new WireReader(new BufferedReadWire(wire), token, timeout, progress).ReadPcx();
    private byte[] ReadPcx()
    {
        Report();
        byte first = Exact(1)[0];
        while(first == 13) first = Exact(1)[0];
        if(first == '#')
        {
            int digits=Exact(1)[0]-'0';
            if(digits is < 1 or > 7 || !int.TryParse(Encoding.ASCII.GetString(Exact(digits)),NumberStyles.None,CultureInfo.InvariantCulture,out int n))
                throw new InvalidDataException("PCX blok başlığı hatalı.");
            Expect(n); var block=Exact(n); PcxCodec.Validate(block); return block;
        }
        var header=new byte[128];header[0]=first;Exact(127).CopyTo(header,1);
        for(int skip=0;!PcxCodec.IsHeader(header);skip++)
        {
            // PCX's manufacturer byte is LF (0x0A); do not strip it as a text terminator.
            if(skip>=8 || header[0] is not (10 or 13)) throw new InvalidDataException("PCX başlığı alınamadı.");
            Array.Copy(header,1,header,0,127);header[127]=Exact(1)[0];
        }
        var info=PcxCodec.Header(header);payloadOffset=total-128;rows=info.Height;completedRows=0;Report();
        using var data=new MemoryStream();data.Write(header);int decoded=0;
        while(decoded<info.DecodedLength)
        {
            byte b=Exact(1)[0];data.WriteByte(b);int run=1;
            if((b&0xC0)==0xC0) {run=b&63;if(run==0)throw new InvalidDataException("PCX sıfır uzunluklu blok.");data.WriteByte(Exact(1)[0]);}
            decoded+=run;if(decoded>info.DecodedLength)throw new InvalidDataException("PCX görüntü sınırı aşıldı.");
            completedRows=decoded/info.Stride;
            if(elapsed.ElapsedMilliseconds-lastProgress>=150) {Report();lastProgress=elapsed.ElapsedMilliseconds;}
        }
        byte[] palette=Exact(769);
        if(palette[0]!=12)throw new InvalidDataException("PCX renk paleti eksik.");
        data.Write(palette);complete=true;Report();return data.ToArray();
    }
}

// PCX is parsed byte by byte. Read the serial transport in chunks so parsing
// never performs one native driver call for each compressed byte.
internal sealed class BufferedReadWire(IWire inner) : IWire
{
    private readonly byte[] buffer = new byte[4096];
    private int offset, length;
    public int Read(byte[] target, int start, int count)
    {
        if(offset==length){length=inner.Read(buffer,0,buffer.Length);offset=0;if(length<=0)return length;}
        int n=Math.Min(count,length-offset);Buffer.BlockCopy(buffer,offset,target,start,n);offset+=n;return n;
    }
    public void Write(byte[] bytes)=>inner.Write(bytes);
    public void Dispose() { } // Non-owning adapter; ScopeSession owns the transport.
}

public sealed class ScopeSession(IWire wire) : IDisposable
{
    public string Identity { get; private set; } = "";
    public int? BaudRate => (wire as IBaudWire)?.BaudRate;
    public int EnableFastBaud(CancellationToken ct)
    {
        if (wire is not IBaudWire serial) throw new NotSupportedException("Bu bağlantıda baud değiştirilemiyor.");
        int before = serial.BaudRate;
        if (before == 19200) return before;
        Send("RS232:BAUD 19200", ct);
        // The scope needs time to program its UART before receiving another command.
        if (ct.WaitHandle.WaitOne(500)) ct.ThrowIfCancellationRequested();
        serial.ChangeBaudRate(19200);
        try { Identify(ct, 3); return serial.BaudRate; }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException)
        {
            // A rejected baud command leaves the scope at its old speed. Verify that
            // speed before retaining the session; never report an unverified link.
            serial.ChangeBaudRate(before);
            try { Identify(ct, 3); return before; }
            catch (Exception retry) when (retry is IOException or TimeoutException or InvalidDataException)
            { throw new IOException("Baud değişiminden sonra cihaz doğrulanamadı. Cihazı bul ile 9600/19200 bağlantısını yeniden ara.", retry); }
        }
    }
    public void Send(string command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); wire.Write(Encoding.ASCII.GetBytes(command.TrimEnd('\r','\n') + "\n"));
    }
    public string Query(string command, CancellationToken ct, int seconds = 30)
    {
        Send(command, ct);
        return new WireReader(wire, ct, TimeSpan.FromSeconds(seconds)).Line();
    }
    public string Identify(CancellationToken ct, int seconds = 6)
    {
        Send("*IDN?", ct);
        var reader = new WireReader(wire, ct, TimeSpan.FromSeconds(seconds));
        do { Identity = reader.Line(4096); } while (Identity.Trim().Equals("DCL", StringComparison.OrdinalIgnoreCase));
        if (!Identity.Replace(" ", "").Contains("TPS2012B", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("TPS2012B bekleniyordu. Cihaz yanıtı: " + Identity);
        if (wire is SerialWire serial) serial.UseTransferTimeout();
        Send("HEADER OFF", ct);
        return Identity;
    }
    public void CheckErrors(CancellationToken ct)
    {
        int status = int.Parse(Query("*ESR?", ct), CultureInfo.InvariantCulture);
        if ((status & 60) != 0) throw new InvalidOperationException("Cihaz komutu reddetti: " + Query("ALLEV?", ct));
    }
    public byte[] Capture(bool inkSaver, bool compressed, int timeout, CancellationToken ct, Action<TransferProgress>? progress = null)
        => Capture(inkSaver, compressed ? "RLE" : "BMP", timeout, ct, progress);
    public byte[] Capture(bool inkSaver, string outputFormat, int timeout, CancellationToken ct, Action<TransferProgress>? progress = null)
    {
        if(outputFormat is not ("BMP" or "RLE" or "PCX"))throw new ArgumentException("Geçersiz ekran biçimi.");
        Send("HEADER OFF", ct);
        var format = Query("HARDCOPY:FORMAT?", ct);
        var port = Query("HARDCOPY:PORT?", ct);
        var ink = Query("HARDCOPY:INKSAVER?", ct);
        var layout = Query("HARDCOPY:LAYOUT?", ct);
        try
        {
            Send("*CLS", ct);
            Send($"HARDCOPY:FORMAT {outputFormat}", ct);
            Send("HARDCOPY:PORT RS232", ct);
            Send("HARDCOPY:LAYOUT PORTRAIT", ct);
            Send($"HARDCOPY:INKSAVER {(inkSaver ? "ON" : "OFF")}", ct);
            CheckErrors(ct);
            Send("*WAI", ct);
            Send("HARDCOPY START", ct);
            var reader=new WireReader(wire, ct, TimeSpan.FromSeconds(timeout), progress);
            return outputFormat == "PCX" ? reader.Pcx() : reader.Bitmap();
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Send($"HARDCOPY:FORMAT {format}", ct); Send($"HARDCOPY:PORT {port}", ct); Send($"HARDCOPY:INKSAVER {ink}", ct); Send($"HARDCOPY:LAYOUT {layout}", ct);
            }
        }
    }
    public List<Waveform> CaptureWaves(IEnumerable<string> sources, CancellationToken ct)
    {
        Send("HEADER OFF", ct);
        return WithStoppedAcquisition(() => TransferWaves(sources, ct), ct);
    }

    public Waveform PreviewWave(string source, CancellationToken ct)
    {
        if (source is not ("CH1" or "CH2")) throw new ArgumentException("Önizleme için CH1 veya CH2 seçin.");
        Send("HEADER OFF", ct);
        return TransferWaves([source], ct).Single();
    }

    public (string Settings, List<Waveform> Waves, byte[] Screen, DateTimeOffset CapturedAt) CaptureMeasurement(
        IEnumerable<string> sources, bool inkSaver, string format, int timeout, CancellationToken ct)
    {
        string settings = GetSettings(ct);
        return WithStoppedAcquisition(() =>
        {
            DateTimeOffset capturedAt = DateTimeOffset.Now;
            var waves = TransferWaves(sources, ct);
            byte[] screen = Capture(inkSaver, format, timeout, ct);
            return (settings, waves, screen, capturedAt);
        }, ct);
    }

    private T WithStoppedAcquisition<T>(Func<T> read, CancellationToken ct)
    {
        string running = Query("ACQUIRE:STATE?", ct);
        // A single-sequence acquisition restores to armed if it was armed on entry.
        Send("ACQUIRE:STATE STOP", ct);
        try { return read(); }
        finally
        {
            if (!ct.IsCancellationRequested) Send($"ACQUIRE:STATE {running}", ct);
        }
    }

    private List<Waveform> TransferWaves(IEnumerable<string> sources, CancellationToken ct)
    {
        var sourceBefore = Query("DATA:SOURCE?", ct);
        var encodingBefore = Query("DATA:ENCDG?", ct);
        var widthBefore = Query("DATA:WIDTH?", ct);
        var startBefore = Query("DATA:START?", ct);
        var stopBefore = Query("DATA:STOP?", ct);
        var result = new List<Waveform>();
        try
        {
            Send("DATA:ENCDG RIBINARY", ct); Send("DATA:WIDTH 1", ct);
            Send("DATA:START 1", ct); Send("DATA:STOP 2500", ct);
            foreach (var source in sources)
            {
                if (!new[] { "CH1", "CH2", "MATH", "REFA", "REFB" }.Contains(source)) throw new ArgumentException("Geçersiz kanal.");
                if (Query($"SELECT:{source}?", ct) is not ("1" or "ON")) throw new InvalidOperationException(source + " cihaz ekranında etkin değil.");
                Send("*CLS", ct); Send($"DATA:SOURCE {source}", ct);
                string preamble = Query("WFMPRE?", ct);
                CheckErrors(ct);
                Send("CURVE?", ct);
                var raw = new WireReader(wire, ct, TimeSpan.FromSeconds(45)).Block();
                result.Add(Waveform.Decode(source, preamble, raw, Identity));
            }
            return result;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Send($"DATA:SOURCE {sourceBefore}", ct); Send($"DATA:ENCDG {encodingBefore}", ct);
                Send($"DATA:WIDTH {widthBefore}", ct); Send($"DATA:START {startBefore}", ct); Send($"DATA:STOP {stopBefore}", ct);
            }
        }
    }
    public string[] GetActiveSources(CancellationToken ct)
    {
        Send("HEADER OFF", ct);
        return new[] { "CH1", "CH2", "MATH", "REFA", "REFB" }.Where(s => Query($"SELECT:{s}?", ct) is "1" or "ON").ToArray();
    }
    public string GetSettings(CancellationToken ct)
    {
        Send("HEADER OFF", ct); string verbose = Query("VERBOSE?", ct);
        try { Send("HEADER ON", ct); Send("VERBOSE ON", ct); return Query("*LRN?", ct); }
        finally { if (!ct.IsCancellationRequested) { Send("HEADER OFF", ct); Send("VERBOSE " + verbose, ct); } }
    }
    public void ApplySettings(string text, CancellationToken ct)
    {
        SettingsCodec.Validate(text);
        Send("*CLS", ct); Send(text, ct);
        if (Query("*OPC?", ct, 60) != "1") throw new InvalidOperationException("Ayar aktarımı tamamlanmadı.");
        Send("HEADER OFF", ct); CheckErrors(ct);
    }
    public void Dispose() => wire.Dispose();
}
