param([switch]$Live)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
# Local to this process. No changes to the Windows environment or shared NuGet configuration.
$env:TEMP = Join-Path $PSScriptRoot '.build\tmp'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.build\cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.build\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $PSScriptRoot '.build\http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $PSScriptRoot '.build\plugins'
$env:NUGET_SCRATCH = Join-Path $PSScriptRoot '.build\scratch'
[void][IO.Directory]::CreateDirectory($env:TEMP)
dotnet restore .\Tests\Dot.Tests.csproj
if ($LASTEXITCODE -ne 0) {throw "Package restore failed."}
dotnet build .\Tests\Dot.Tests.csproj -c Release --no-restore -warnaserror
if ($LASTEXITCODE -ne 0) {throw "Build failed."}
$options = @('.\obj\screens')
if ($Live) { $options += '--live' }
dotnet run --project .\Tests\Dot.Tests.csproj -c Release --no-build -- @options
if ($LASTEXITCODE -ne 0) {throw "Checks failed."}
dotnet publish .\Dot.csproj --no-restore -c Release -o .\out -p:DebugType=None
if ($LASTEXITCODE -ne 0) {throw "Publish failed. If Dot is running, right-click its orb and choose Quit Dot first."}
Write-Output "Ready to open $PSScriptRoot\out\Dot.exe"
