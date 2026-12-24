# KFKScope

Tektronix TPS2012B için Türkçe Windows masaüstü uygulaması. Osiloskobun ekranını seri bağlantı üzerinden yakalar, dalga verilerini analiz eder ve ölçümleri deney oturumlarında toplar.

**[Windows kurulum dosyasını indir](https://github.com/kaanfurkankaya/KFKScope/releases/latest)**

![KFKScope Demo dalga analizi. Kanal grafiği, referans dalga ve Vpp, RMS, frekans ile görev oranı ölçümleri.](docs/screenshots/dalga-analizi.png)

| Ekran yakalama | Deney oturumları |
| --- | --- |
| [![KFKScope Demo ekran yakalama görünümü](docs/screenshots/ekran-yakalama.png)](docs/screenshots/ekran-yakalama.png) | [![KFKScope Demo deney oturumları görünümü](docs/screenshots/deney-oturumlari.png)](docs/screenshots/deney-oturumlari.png) |

## Kurulum ve ilk bağlantı

1. Windows 11 x64 veya Windows 10 22H2 x64 üzerinde sürüm sayfasındaki `KFKScope-Kurulum-…-x64.exe` dosyasını çalıştır. Paket .NET çalışma zamanını ve FTDI, CH340/CH341, CP210x sürücülerini içerir. Sürücü seçeneği açıksa Windows yönetici onayı ister.
2. TPS2012B’yi uygun RS232 kablosu veya USB–RS232 dönüştürücü ile bağla. Cihazda **UTILITY → Options → RS232 Setup** menüsünde başlangıç için **9600 baud**, **Hardflagging (RTS/CTS)**, **Parity None** ve **EOL LF** seç.
3. KFKScope’ta **Cihazı bul** ile bağlantıyı kur. Cihaz olmadan denemek için Başlat menüsündeki **KFKScope Demo** kısayolunu aç.

## Özellikler

- Osiloskop ekranını kaydetme, not ekleme ve ayrı pencerede canlı izleme.
- Dalga verilerini CSV/TXT olarak dışa aktarma, A/B imleçleriyle ölçüm ve referans dalgayla karşılaştırma.
- Cihaz ayarlarını okuma ve geri yükleme.
- Dalga, ekran, ayar ve notları tek `.kfkscope` deney dosyasına toplama. CompactFlash **Save All** klasörlerini içe aktarma ve yazdırılabilir HTML raporu oluşturma.

## Kaynaktan derleme

Windows’ta .NET 8 SDK ile depo kökünde çalıştır.

```powershell
dotnet run --project src/ScopeDesk/ScopeDesk.csproj -c Release -- --demo
dotnet run --project tests/ScopeDesk.Tests.csproj -c Release
.\tools\build.ps1
```

`tools/build.ps1`, testleri çalıştırır ve .NET çalışma zamanı dahil x64 uygulamasını `Uygulama/` klasörüne çıkarır. Tek dosyalık setup üretmek için [kurulum paketi adımlarına](tools/installer/README.md) bak.

- [src/ScopeDesk](src/ScopeDesk/) · WPF arayüzü
- [src/ScopeDesk.Core](src/ScopeDesk.Core/) · Seri protokol, dalga analizi ve deney dosyaları
- [tests](tests/) · Protokol ve veri testleri
