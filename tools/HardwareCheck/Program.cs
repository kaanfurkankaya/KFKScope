using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScopeDesk.Core;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if(args.Length is < 2 or > 3)throw new ArgumentException("HardwareCheck COM6 output-folder [trace|pcx]");
        string port=ConnectionProfile.NormalizePort(args[0]),folder=Path.GetFullPath(args[1]);
        bool trace=args.Length==3 && args[2]=="trace",pcx=args.Length==3 && args[2]=="pcx",compare=args.Length==3 && args[2]=="compare";
        Directory.CreateDirectory(folder);using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var found=ScopeDiscovery.Find(ConnectionProfile.Candidates([port],trace||pcx||compare?19200:9600,Handshake.RequestToSend,Parity.None),
            p=>trace?new TraceWire(new SerialWire(p.Port,p.Baud,p.Flow,p.Parity,1000)):new SerialWire(p.Port,p.Baud,p.Flow,p.Parity,1000),cts.Token);
        using var scope=found.Session;Console.WriteLine($"Connected: {scope.Identity} / {scope.BaudRate} baud");
        var results=new List<object>();
        void Capture(string name,string format)
        {
            var timer=Stopwatch.StartNew();var updates=new List<TransferProgress>();int lastPercent=-10;
            var bytes=scope.Capture(true,format,120,cts.Token,p=>{
                updates.Add(p);
                if(p.Percent is int percent && percent>=lastPercent+10){Console.WriteLine($"{name}: {percent}% ({p.ReceivedBytes} bytes)");lastPercent=percent;}
            });
            timer.Stop();File.WriteAllBytes(Path.Combine(folder,name+(format=="PCX"?".pcx":".bmp")),bytes);
            BitmapSource frame;
            if(format=="PCX"){
                var pixels=PcxCodec.Decode(bytes);
                frame=BitmapSource.Create(pixels.Width,pixels.Height,96,96,PixelFormats.Bgra32,null,pixels.Bgra,pixels.Width*4);
            }else{
                using var stream=new MemoryStream(bytes);frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            }
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(frame));
            using(var output=File.Create(Path.Combine(folder,name+".png")))encoder.Save(output);
            var known=updates.Where(p=>p.Percent!=null).ToArray();
            if(known.Length==0 || known[^1].Percent!=100 || known[^1].ReceivedBytes!=bytes.Length ||
                !known.Select(p=>p.ReceivedBytes).SequenceEqual(known.Select(p=>p.ReceivedBytes).Order()))
                throw new InvalidDataException("Progress was not monotonic or did not complete.");
            results.Add(new{Name=name,Format=format,Baud=scope.BaudRate,Bytes=bytes.Length,Seconds=timer.Elapsed.TotalSeconds,
                frame.PixelWidth,frame.PixelHeight,PayloadSeconds=known[^1].Elapsed.TotalSeconds,ProgressUpdates=known.Length,
                Percentages=known.Select(p=>p.Percent).ToArray(),SHA256=Convert.ToHexString(SHA256.HashData(bytes))});
            Console.WriteLine($"RESULT {name}: {bytes.Length} bytes, {timer.Elapsed.TotalSeconds:F3}s, {frame.PixelWidth}x{frame.PixelHeight}");
            File.WriteAllText(Path.Combine(folder,"report.json"),JsonSerializer.Serialize(
                new{Identity=scope.Identity,Port=port,Recorded=DateTimeOffset.Now,Results=results},new JsonSerializerOptions{WriteIndented=true}));
        }
        if(trace){Capture("rle-trace","RLE");return;}
        if(compare){for(int i=1;i<=2;i++){Capture("rle-compare-"+i,"RLE");Capture("pcx-compare-"+i,"PCX");}return;}
        if(pcx){for(int i=1;i<=3;i++)Capture("pcx-fast-"+i,"PCX");return;}
        Capture("bmp-original-speed","BMP");Capture("rle-original-speed","RLE");
        Console.WriteLine("Verified baud: "+scope.EnableFastBaud(cts.Token));
        for(int i=1;i<=3;i++)Capture("rle-fast-"+i,"RLE");
        Console.WriteLine("PASS: physical captures decoded, actual progress monotonic and complete.");
    }
}

internal sealed class TraceWire(SerialWire inner) : IBaudWire
{
    private readonly Stopwatch timer=Stopwatch.StartNew();
    public int BaudRate=>inner.BaudRate;
    public void ChangeBaudRate(int baud)=>inner.ChangeBaudRate(baud);
    public int Read(byte[] bytes,int offset,int count)=>inner.Read(bytes,offset,count);
    public void Write(byte[] bytes){Console.WriteLine($"{timer.Elapsed.TotalSeconds:F3}s WRITE {Encoding.ASCII.GetString(bytes).Trim()}");inner.Write(bytes);}
    public void Dispose()=>inner.Dispose();
}
