param(
    [Parameter(Mandatory)][string]$SupportRoot,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\dist'),
    [string]$CompilerPath = (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$SupportRoot = (Resolve-Path -LiteralPath $SupportRoot).Path
$CompilerPath = (Resolve-Path -LiteralPath $CompilerPath).Path
$OutputDirectory = [IO.Path]::GetFullPath((New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName)
$driverDirectory = Join-Path $projectRoot 'drivers'
$supportDrivers = Join-Path $SupportRoot 'drivers'
$guidePath = (Resolve-Path -LiteralPath (
    Join-Path $SupportRoot 'EskiUyg\Textronix_osiloskop_program_kurulumu.pdf'
)).Path
$manifest = Get-Content -LiteralPath (Join-Path $driverDirectory 'manifest.json') -Raw | ConvertFrom-Json

foreach ($file in $manifest.Files) {
    $filePath = Join-Path $supportDrivers $file.Path
    if ((Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash -ne $file.SHA256) {
        throw "Driver file does not match the manifest: $filePath"
    }
}
foreach ($catalog in $manifest.CatalogSignatures) {
    $catalogPath = Join-Path $supportDrivers $catalog.Path
    if ((Get-AuthenticodeSignature -LiteralPath $catalogPath).Status -ne 'Valid') {
        throw "Driver catalog signature is invalid: $catalogPath"
    }
}

$stagingRoot = (New-Item -ItemType Directory -Path (
    Join-Path ([IO.Path]::GetTempPath()) ('KFKScope-setup-' + [Guid]::NewGuid().ToString('N'))
)).FullName

try {
    $publishDirectory = (New-Item -ItemType Directory -Path (Join-Path $stagingRoot 'app')).FullName
    $stagedDrivers = (New-Item -ItemType Directory -Path (Join-Path $stagingRoot 'drivers')).FullName
    foreach ($file in $manifest.Files) {
        $destination = Join-Path $stagedDrivers $file.Path
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $supportDrivers $file.Path) -Destination $destination
    }
    foreach ($file in @('Kabloyu-Tani.cmd', 'Kabloyu-Tani.ps1', 'Surucu-Kur.cmd', 'Surucu-Kur.ps1', 'README.md', 'manifest.json')) {
        Copy-Item -LiteralPath (Join-Path $driverDirectory $file) -Destination $stagedDrivers
    }

    & (Join-Path $projectRoot 'tools\build.ps1') -OutputDirectory $publishDirectory
    $application = Get-Item -LiteralPath (Join-Path $publishDirectory 'KFKScope.exe')
    $version = ($application.VersionInfo.ProductVersion -split '\+', 2)[0]

    $runtimeConfig = Get-Content -LiteralPath (Join-Path $publishDirectory 'KFKScope.runtimeconfig.json') -Raw | ConvertFrom-Json
    $assets = Get-Content -LiteralPath (Join-Path $projectRoot 'src\ScopeDesk\obj\project.assets.json') -Raw | ConvertFrom-Json
    $licenses = (New-Item -ItemType Directory -Path (Join-Path $publishDirectory 'Lisanslar')).FullName
    $licenseFiles = @{
        'Microsoft.NETCore.App'        = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
        'Microsoft.WindowsDesktop.App' = @('LICENSE')
    }
    foreach ($framework in $runtimeConfig.runtimeOptions.includedFrameworks) {
        $package = $framework.name.ToLowerInvariant() + '.runtime.win-x64'
        $runtimeFolder = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ (Join-Path $package $framework.version) } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
            Select-Object -First 1
        if (!$runtimeFolder) {
            throw "Runtime package not found: $package $($framework.version)"
        }
        foreach ($file in $licenseFiles[$framework.name]) {
            $licenseName = if ($file -eq 'LICENSE') { 'LICENSE.TXT' } else { $file }
            Copy-Item -LiteralPath (Join-Path $runtimeFolder $file) -Destination (
                Join-Path $licenses ($framework.name + '-' + $licenseName)
            )
        }
    }

    $compilerArgs = @(
        '/Q'
        "/DProjectRoot=$projectRoot"
        "/DPublishDir=$publishDirectory"
        "/DDriverDir=$stagedDrivers"
        "/DGuidePath=$guidePath"
        "/DAppVersion=$version"
        "/DOutputDir=$OutputDirectory"
        (Join-Path $PSScriptRoot 'KFKScope.iss')
    )
    & $CompilerPath @compilerArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation failed (exit code $LASTEXITCODE)."
    }
    Get-Item -LiteralPath (Join-Path $OutputDirectory "KFKScope-Kurulum-$version-x64.exe")
} finally {
    if ([IO.Path]::GetDirectoryName($stagingRoot) -eq
            [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and
        (Split-Path -Leaf $stagingRoot) -match '^KFKScope-setup-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}
