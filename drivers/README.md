# USB–RS232 sürücüleri

**Okul paketiyle eşleştirme (v1.1.0):** `EskiUyg/Textronix_osiloskop_program_kurulumu.pdf` FTDI CDM 2.08.30 kurulumunu, ardından seri `ASRL3::INSTR` / COM3 bağlantısını gösteriyor. Yanındaki orijinal `ftdibus.inf` ve `ftdiport.inf` dosyaları 12 Temmuz 2013 tarihli 2.08.30 sürümü; VID_0403/PID_6001 dahil FTDI aygıtlarını destekliyor. İki eski katalog imzası da geçerli bulundu. Bu bulgu okulun kullandığı bağlantı ailesini doğrular; henüz takılmamış kablonun kişisel donanım kimliğini doğrulamaz.

Burada hazırlanan mevcut FTDI 2.12.36.20 paketi aynı bus + sanal COM yolunu sunar. Eski 2.08.30 paketinin INF dosyası Windows 2000–8 dönemini listeler. Windows 11'de çalışan mevcut sürücüyü eski sürüme zorla düşüren bir işlem yapılmadı. Kablo bağlanınca donanım kimliği eşleştirilerek gerekirse uygun paket kurulmalıdır. TekVISA'nin arama/ASRL katmanının karşılığı uygulamadaki **Cihazı bul** ve doğrudan COM erişimidir.

OpenChoice bu bilgisayarda aynı kabloyla çalışıyorsa COM sürücüsü zaten kurulu olabilir. ScopeDesk TekVISA istemez; Windows'un COM sürücüsünü kullanır. Yeni sürücüyü yalnız cihaz Aygıt Yöneticisi'nde görünmüyorsa veya hata bildiriyorsa kurun.

1. USB kablosunu takın. `Kabloyu-Tani.cmd` dosyasını çalıştırın. Ad, COM portu, USB VID/PID ve Windows aygıt hata kodu `Kablo-Raporu.txt` dosyasına yazılır.
2. Uygulamada **Yenile** ile portu seçin. Port görünüyorsa önce doğrudan bağlanmayı deneyin.
3. Sürücü gerekiyorsa **Surucu-Kur.cmd** aracında rapordaki doğru aileyi seçin. Araç seçimi gösterir, EVET yanıtından sonra Windows yönetici onayı ister; yalnız seçilen aileyi yükler. Paket imzası doğrulanmadan yüklemez. Sonuç `Surucu-Kurulum.log` dosyasına yazılır.

| Aile | Yaygın donanım kimliği | Klasördeki sürüm |
| --- | --- | --- |
| FTDI | VID_0403; FT232 genellikle PID_6001 | 2.12.36.20, bus + port paketleri |
| WCH CH340 / CH341 | VID_1A86, PID_7523 / 5523 | 3.9.2024.9 |
| Silicon Labs CP210x | VID_10C4, çoğunlukla PID_EA60 | 11.5.0.417 |
| Prolific PL2303 | VID_067B | Yerel paket yok; aşağıdaki resmi bağlantı |

VID tek başına kesin model kanıtı değildir; INF dosyasının desteklediği PID ve cihaz modeli de eşleşmelidir. Aynı üreticinin farklı ürününe bu paketi zorlamayın. USB–TTL UART kartı, RS232 elektrik seviyeli dönüştürücü yerine kullanılamaz.

Bu klasördeki dört paket 16 Ekim 2026'da bu bilgisayarın **mevcut Windows Driver Store** deposundan `pnputil /export-driver` ile kopyalandı. Bunlar uygulamanın yazdığı özel sürücüler değildir. `.cat` kataloglarının Microsoft Windows Hardware Compatibility Publisher imzaları geçerli olarak doğrulandı. Kaynak OEM kimlikleri ve SHA256 özetleri `manifest.json` dosyasındadır. Paketler değiştirilmedi; mevcut sürücüler kaldırılmadı ve hazırlık sırasında hiçbir sürücü kurulmadı. Bunların sizin takacağınız kabloyla eşleşmesi henüz doğrulanmadı.

Resmi indirme ve destek sayfaları:

- [FTDI VCP](https://ftdichip.com/drivers/vcp-drivers/)
- [Silicon Labs CP210x](https://www.silabs.com/software-and-tools/usb-to-uart-bridge-vcp-drivers)
- [WCH CH341SER](https://www.wch.cn/downloads/CH341SER_EXE.html)
- [Prolific PL2303GS ve sürücüler](https://www.prolific.com.tw/portfolio-item/pl2303gs/)
- [Tektronix TPS2000B kullanıcı kılavuzu](https://download.tek.com/manual/071273300web_0.pdf)

PowerShell dosyaları kurum politikasınca engellenirse sistem politikasını değiştirmek gerekmez: Aygıt Yöneticisi → ilgili aygıt → Sürücüyü güncelle → Bilgisayarımdaki sürücülere gözat → bu klasör, Alt klasörleri dahil et. Windows yalnız donanımla eşleşen imzalı paketi seçer.
