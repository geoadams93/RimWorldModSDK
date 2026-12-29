<#
.SYNOPSIS
  Bootstraps RimSdk: builds the rimsdk tool, locates RimWorld and builds the SDK library.
.EXAMPLE
  ./build.ps1
  ./build.ps1 -Game "D:\SteamLibrary\steamapps\common\RimWorld" -Test
#>
param(
    [string]$Game,
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Invoke-Step([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK (10 or newer) is required: https://dotnet.microsoft.com/download'
}

Write-Host '==> Building the rimsdk tool'
Invoke-Step dotnet @('build', 'src/RimSdk.Tool/RimSdk.Tool.csproj', '-c', 'Release', '-nologo', '-v:q')

if ($Game) {
    Invoke-Step dotnet @('artifacts/tool/rimsdk.dll', 'setup', '--game', $Game)
} elseif (-not (Test-Path RimSdk.user.props)) {
    Invoke-Step dotnet @('artifacts/tool/rimsdk.dll', 'setup')
}

Write-Host '==> Building RimSdk (generates the typed vanilla catalog)'
Invoke-Step dotnet @('build', 'src/RimSdk/RimSdk.csproj', '-nologo', '-v:q')

if ($Test) {
    Write-Host '==> Running the tests'
    Invoke-Step dotnet @('test', 'tests/RimSdk.Tests', '-nologo')
}

Write-Host ''
Write-Host 'RimSdk is ready. Create a mod with:  .\rimsdk new MyMod --output ..\MyMod'
