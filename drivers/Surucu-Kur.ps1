param([ValidateSet('', 'FTDI', 'CH341', 'CP210x')][string]$Family = '')
$ErrorActionPreference = 'Stop'
$families = @{
    'FTDI' = @('ftdibus.inf', 'ftdiport.inf')
    'CH341' = @('CH341SER.INF')
    'CP210x' = @('silabser.inf')
}
if (!$Family) {
    $ids = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPDeviceID -like 'USB*' } | Select-Object -ExpandProperty PNPDeviceID)
    $detected = @()
    if ($ids -match 'VID_0403') { $detected += 'FTDI' }
    if ($ids -match 'VID_1A86&PID_(7523|5523)') { $detected += 'CH341' }
    if ($ids -match 'VID_10C4&PID_EA60') { $detected += 'CP210x' }
    Write-Host 'Bu paketler mevcut Windows surucu deposundan disari aktarildi. Yalniz uygun donusturucunun surucusunu kurun.'
    Write-Host ('Algilanan olasi aileler: ' + ($detected -join ', '))
    Write-Host 'FTDI / CH341 / CP210x yazin. Emin degilseniz Kabloyu-Tani.cmd dosyasini kullanin.'
    $Family = Read-Host 'Kurulacak aile (bos = iptal)'
    if (!$families.ContainsKey($Family)) { Write-Host 'Islem yapilmadi.'; Read-Host 'Kapatmak icin Enter'; exit }
    $confirm = Read-Host "$Family surucusunu kurmak icin EVET yazin"
    if ($confirm -cne 'EVET') { exit }
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (!$admin) {
    Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -ArgumentList @('-NoProfile', '-File', ('"' + $PSCommandPath + '"'), '-Family', $Family) -Wait
    Write-Host 'Kurulum islemi sona erdi. Sonucu Surucu-Kurulum.log dosyasindan ve Aygit Yoneticisinden kontrol edin.'
    Read-Host 'Kapatmak icin Enter'
    exit
}
$log = Join-Path $PSScriptRoot 'Surucu-Kurulum.log'
"$(Get-Date -Format o) - $Family" | Out-File -LiteralPath $log -Encoding UTF8
foreach ($name in $families[$Family]) {
    $files = @(Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -File | Where-Object { $_.Name -ieq $name })
    if ($files.Count -ne 1) { throw "Surucu dosyasi bulunamadi veya belirsiz: $name" }
    $catalogs = @(Get-ChildItem -LiteralPath $files[0].DirectoryName -Filter '*.cat')
    if ($catalogs.Count -eq 0) { throw 'Surucu katalog imzasi bulunamadi.' }
    foreach ($catalog in $catalogs) {
        if ((Get-AuthenticodeSignature -LiteralPath $catalog.FullName).Status -ne 'Valid') { throw 'Surucu katalog imzasi dogrulanamadi.' }
    }
    $output = & pnputil.exe /add-driver $files[0].FullName /install 2>&1
    $code = $LASTEXITCODE
    $output | Out-File -LiteralPath $log -Append -Encoding UTF8
    "ExitCode: $code" | Out-File -LiteralPath $log -Append -Encoding UTF8
    if ($code -notin @(0, 3010)) { throw "Kurulum basarisiz ($code). Log: $log" }
}
