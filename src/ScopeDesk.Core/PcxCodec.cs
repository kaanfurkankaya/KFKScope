using System.Buffers.Binary;

namespace ScopeDesk.Core;

public sealed record PcxHeader(int Width, int Height, int Stride)
{
    public int DecodedLength => Stride * Height;
}
public sealed record PcxPixels(int Width, int Height, byte[] Bgra);

// TPS2000B PCX: version 5, 8-bit indexed, one plane and a trailing RGB palette.
// Pixel order and palette are preserved; no graph reconstruction or resampling.
public static class PcxCodec
{
    public static bool IsHeader(ReadOnlySpan<byte> b) => b.Length >= 4 && b[0] == 10 && b[1] == 5 && b[2] == 1 && b[3] == 8;
    public static PcxHeader Header(ReadOnlySpan<byte> b)
    {
        if(b.Length<128 || !IsHeader(b) || b[65]!=1)throw new InvalidDataException("Desteklenmeyen PCX görüntüsü. Hızlı aktarımı kapatıp BMP deneyin.");
        int width=BinaryPrimitives.ReadUInt16LittleEndian(b[8..])-BinaryPrimitives.ReadUInt16LittleEndian(b[4..])+1;
        int height=BinaryPrimitives.ReadUInt16LittleEndian(b[10..])-BinaryPrimitives.ReadUInt16LittleEndian(b[6..])+1;
        int stride=BinaryPrimitives.ReadUInt16LittleEndian(b[66..]);
        if(width is < 1 or > 2048 || height is < 1 or > 2048 || stride<width || stride>4096 || stride*height>8_000_000)
            throw new InvalidDataException("Geçersiz PCX boyutu veya satır uzunluğu.");
        return new(width,height,stride);
    }
    public static void Validate(byte[] bytes) => Decode(bytes);
    public static PcxPixels Decode(byte[] bytes)
    {
        var h=Header(bytes);var indices=new byte[h.DecodedLength];int pos=128,decoded=0;
        byte Read() => pos<bytes.Length ? bytes[pos++] : throw new InvalidDataException("Eksik PCX görüntüsü.");
        while(decoded<indices.Length)
        {
            byte value=Read();int run=1;
            if((value&0xC0)==0xC0){run=value&63;if(run==0)throw new InvalidDataException("PCX sıfır uzunluklu blok.");value=Read();}
            if(run>indices.Length-decoded)throw new InvalidDataException("PCX görüntü sınırı aşıldı.");
            Array.Fill(indices,value,decoded,run);decoded+=run;
        }
        if(Read()!=12 || bytes.Length-pos!=768)throw new InvalidDataException("Eksik veya bozuk PCX renk paleti.");
        var pixels=new byte[h.Width*h.Height*4];
        for(int y=0;y<h.Height;y++)for(int x=0;x<h.Width;x++)
        {
            int palette=pos+indices[y*h.Stride+x]*3, pixel=(y*h.Width+x)*4;
            pixels[pixel]=bytes[palette+2];pixels[pixel+1]=bytes[palette+1];pixels[pixel+2]=bytes[palette];pixels[pixel+3]=255;
        }
        return new(h.Width,h.Height,pixels);
    }
}
