param([switch]$SkipTests, [string]$OutputDirectory = 'Uygulama')
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
Push-Location $taskRoot
try {
    if (!$SkipTests) {
        dotnet run --project tests/ScopeDesk.Tests.csproj -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Protokol testleri basarisiz.' }
    }
    dotnet publish src/ScopeDesk/ScopeDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Publish basarisiz.' }
    if ([IO.Path]::GetFullPath($OutputDirectory) -ne (Join-Path $taskRoot 'Uygulama')) { return }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut((Join-Path $taskRoot 'KFKScope.lnk'))
    $shortcut.TargetPath = Join-Path $taskRoot 'Uygulama\KFKScope.exe'
    $shortcut.WorkingDirectory = $taskRoot
    $shortcut.IconLocation = $shortcut.TargetPath + ',0'
    $shortcut.Description = 'TPS2012B ekran, dalga ve ayar aktarimi'
    $shortcut.Save()
    $runKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run', $true)
    if ($null -ne $runKey) {
        try {
            $legacyCommand = '"' + (Join-Path $taskRoot 'Uygulama\ScopeDesk.exe') + '"'
            if ($runKey.GetValue('ScopeDesk') -eq $legacyCommand) {
                if ($null -eq $runKey.GetValue('KFKScope')) { $runKey.SetValue('KFKScope', '"' + $shortcut.TargetPath + '"') }
                $runKey.DeleteValue('ScopeDesk', $false)
            }
        } finally { $runKey.Dispose() }
    }
    # Only obsolete app artifacts; preserve runtime, recordings, and shared core files.
    foreach ($name in @('ScopeDesk.exe', 'ScopeDesk.dll', 'ScopeDesk.deps.json', 'ScopeDesk.runtimeconfig.json', 'ScopeDesk.pdb')) {
        $legacyFile = Join-Path $taskRoot ('Uygulama\' + $name)
        if (Test-Path -LiteralPath $legacyFile) { Remove-Item -LiteralPath $legacyFile }
    }
    $legacyShortcut = Join-Path $taskRoot 'ScopeDesk.lnk'
    if (Test-Path -LiteralPath $legacyShortcut) { Remove-Item -LiteralPath $legacyShortcut }
} finally { Pop-Location }
