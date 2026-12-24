$ErrorActionPreference = 'Stop'
$report = Join-Path $PSScriptRoot 'Kablo-Raporu.txt'
$devices = @(Get-CimInstance Win32_PnPEntity | Where-Object {
    $_.PNPClass -eq 'Ports' -or ($_.PNPDeviceID -like 'USB*' -and ($_.ConfigManagerErrorCode -ne 0 -or $_.PNPDeviceID -match 'VID_(0403|10C4|1A86|067B)'))
})
$lines = @('ScopeDesk USB / COM raporu', (Get-Date -Format o), '')
if ($devices.Count -eq 0) {
    $lines += 'Bagli USB-seri donusturucu veya COM portu bulunamadi. Kabloyu takip yeniden calistirin.'
} else {
    foreach ($device in $devices) {
        $vendor = switch -Regex ($device.PNPDeviceID) {
            'VID_0403' { 'FTDI'; break }
            'VID_10C4' { 'Silicon Labs CP210x'; break }
            'VID_1A86' { 'WCH CH340/CH341 (PID modelini kontrol edin)'; break }
            'VID_067B' { 'Prolific PL2303 (resmi uretici surucusu gerekli)'; break }
            default { 'Diger / yerlesik COM' }
        }
        $lines += @('Ad: ' + $device.Name, 'Donanim: ' + $device.PNPDeviceID, 'Aile: ' + $vendor, 'Aygit hata kodu: ' + $device.ConfigManagerErrorCode, '')
    }
}
$lines += 'Durum 0: Windows aygit sorunu bildirmiyor. Bu rapor osiloskopla fiziksel iletisimi dogrulamaz.'
$lines | Set-Content -LiteralPath $report -Encoding UTF8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "Rapor: $report"
Read-Host 'Kapatmak icin Enter'
