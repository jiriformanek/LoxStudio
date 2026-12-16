param([string]$Sample, [switch]$NoRestore)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$sdk = 'dotnet'
if (Test-Path -LiteralPath "$PSScriptRoot/.tools/dotnet/dotnet.exe") {
    $env:DOTNET_ROOT = "$PSScriptRoot/.tools/dotnet"
    $env:DOTNET_CLI_HOME = "$PSScriptRoot/.tools/home"
    $env:NUGET_PACKAGES = "$PSScriptRoot/.tools/packages"
    $sdk = "$env:DOTNET_ROOT/dotnet.exe"
}
if ($Sample) {
    $env:LOXONESTUDIO_SAMPLE = (Resolve-Path -LiteralPath $Sample).Path
}
$buildOptions = @()
if ($NoRestore) { $buildOptions += '--no-restore' }
& $sdk build "$PSScriptRoot/LoxoneStudio.slnx" --configuration Release -m:1 @buildOptions
if ($LASTEXITCODE) { throw 'Build failed.' }
& $sdk test "$PSScriptRoot/tests/LoxoneStudio.Tests" --configuration Release --no-build -m:1
if ($LASTEXITCODE) { throw 'Tests failed.' }
& $sdk test "$PSScriptRoot/tests/LoxoneStudio.Editor.Tests" --configuration Release --no-build -m:1
if ($LASTEXITCODE) { throw 'Editor tests failed.' }
$cli = "$PSScriptRoot/src/LoxoneStudio.Cli/bin/Release/net10.0/loxstudio.dll"
$graph = & $sdk $cli expand "$PSScriptRoot/examples/rooms.json" | ConvertFrom-Json
if ($LASTEXITCODE -or $graph.Blocks.Count -ne 2 -or $graph.Wires.Count -ne 6 -or $graph.Storage.Count -ne 5) {
    throw 'Room example failed.'
}
Write-Output 'Room example passed.'
$preview = & $sdk $cli preview "$PSScriptRoot/examples/lighting.json" | ConvertFrom-Json
if ($LASTEXITCODE -or $preview.Count -ne 2 -or $preview[0].Blocks.Count -ne 5 -or $preview[1].Wires.Count -ne 10) {
    throw 'Lighting preview failed.'
}
Write-Output 'Lighting preview passed.'
