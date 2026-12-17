# Builds the release files and their checksums in publish\release:
#   HelloOtp-v<version>-win-x64.zip   Windows, with the PowerShell installer
#   hellootp_<version>_amd64.deb      Debian and Ubuntu, including Kubuntu
# The tree must be committed, so a release always matches a commit. Needs the .NET 10 SDK.
# -AllowDirty builds a test copy from uncommitted changes. Never publish one.

param([switch]$AllowDirty)

$ErrorActionPreference = 'Stop'

$repository = Split-Path $PSScriptRoot -Parent
if (-not $AllowDirty -and (git -C $repository status --porcelain)) {
    throw 'Commit your changes first, so the release matches a commit.'
}

# Avalonia's build tools send usage statistics unless told not to. The Linux project also excludes them.
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
# Every file in the .deb gets the time of the last commit, so rebuilding a commit gives the same contents.
$env:SOURCE_DATE_EPOCH = (git -C $repository log -1 --format=%ct)

[xml]$properties = Get-Content (Join-Path $repository 'Directory.Build.props')
$version = $properties.Project.PropertyGroup.Version
$output = Join-Path $repository 'publish\release'
$stage = Join-Path $output 'stage'
$linux = Join-Path $output 'linux'
$zip = Join-Path $output "HelloOtp-v$version-win-x64.zip"
$deb = Join-Path $output "hellootp_${version}_amd64.deb"

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

function Write-Checksum($file) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$file.sha256", "$hash  $(Split-Path $file -Leaf)`n")
    Write-Host "Built $file"
    Write-Host "SHA-256 $hash"
}

# Windows. No debug files, and ContinuousIntegrationBuild keeps this PC's folder paths out of the exe.
dotnet publish (Join-Path $repository 'src\HelloOtp\HelloOtp.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true -o $stage
if ($LASTEXITCODE -ne 0) { throw 'The Windows build failed.' }

Copy-Item (Join-Path $PSScriptRoot 'install.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1'), (Join-Path $repository 'LICENSE') $stage
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item $stage -Recurse -Force
Write-Checksum $zip

# Linux. A plain folder rather than one file, so nothing is unpacked to disk when the app starts.
dotnet publish (Join-Path $repository 'src\HelloOtp.Linux\HelloOtp.Linux.csproj') -c Release -r linux-x64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true -o $linux
if ($LASTEXITCODE -ne 0) { throw 'The Linux build failed.' }

dotnet run --project (Join-Path $repository 'tools\MakeDeb\MakeDeb.csproj') -c Release -- `
    $linux (Join-Path $repository 'packaging\linux') $version $deb
if ($LASTEXITCODE -ne 0) { throw 'The Debian package could not be built.' }
Remove-Item $linux -Recurse -Force
Write-Checksum $deb
