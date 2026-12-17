param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$sdk = if (Test-Path "$PSScriptRoot/.tools/dotnet/dotnet.exe") { "$PSScriptRoot/.tools/dotnet/dotnet.exe" } else { 'dotnet' }
$options = @()
if ($Offline) { $options += @('--source', "$PSScriptRoot/.tools/packages", '-p:NuGetAudit=false') }
$stage = "$PSScriptRoot/src/LoxoneStudio.Editor/obj/house-publish"
& $sdk publish "$PSScriptRoot/src/LoxoneStudio.Editor/LoxoneStudio.Editor.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:DebugType=None -m:1 -o $stage @options
if ($LASTEXITCODE) { throw 'Editor publish failed.' }
$build = New-Item -ItemType Directory -Force -Path "$PSScriptRoot/Build"
$target = Join-Path $build.FullName 'LoxoneStudio.exe'
Copy-Item -LiteralPath "$stage/LoxoneStudio.Editor.exe" -Destination $target -Force
Write-Output "Published $target"
