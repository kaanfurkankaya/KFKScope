# Windows kurulum paketi

Setup derlemek için Windows, .NET 8 SDK ve Inno Setup 6 gerekir. Son kullanıcı için yayınlanan setup, .NET çalışma zamanını ve USB–RS232 sürücülerini içerir.

1. [KFKScope 1.4.0 kurulum dosyasını](https://github.com/kaanfurkankaya/KFKScope/releases/tag/v1.4.0) kullanarak uygulamayı kur ya da sürücü ve kılavuz dosyalarını içeren hazır KFKScope klasörünü kullan.
2. Depo kökünde aşağıdaki komutu çalıştır. Kurulumda farklı bir hedef klasör seçtiysen o yolu ver.

~~~powershell
.\tools\installer\build-setup.ps1 -SupportRoot "$env:LOCALAPPDATA\Programs\KFKScope"
~~~

Betiğin girdileri destek klasöründeki imzalı sürücü dosyaları ve bağlantı kılavuzudur. Betik sürücüleri [dosya özetleri ve imzalarına](../../drivers/manifest.json) göre doğrular, uygulamayı test edip x64 olarak derler ve setup dosyasını depo kökündeki `dist/` klasörüne yazar.
