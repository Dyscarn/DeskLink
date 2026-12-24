[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",

    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$dist = Join-Path $root "dist"
$hostOut = Join-Path $dist "DeskLink.Host-$Runtime"
$viewerOut = Join-Path $dist "DeskLink.Viewer-$Runtime"

if (Test-Path $dist) {
    Remove-Item $dist -Recurse -Force
}

New-Item -ItemType Directory -Path $dist | Out-Null

function Publish-Project {
    param(
        [string]$Project,
        [string]$Output
    )

    $projectPath = Join-Path $root $Project

    dotnet publish $projectPath `
        --configuration $Configuration `
        --runtime $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        --output $Output

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $Project (exit code $LASTEXITCODE)."
    }
}

Publish-Project "DeskLink.Host/DeskLink.Host.csproj" $hostOut
Publish-Project "DeskLink.Viewer/DeskLink.Viewer.csproj" $viewerOut

Compress-Archive -Path (Join-Path $hostOut "*") -DestinationPath (Join-Path $dist "DeskLink.Host-$Runtime.zip") -Force
Compress-Archive -Path (Join-Path $viewerOut "*") -DestinationPath (Join-Path $dist "DeskLink.Viewer-$Runtime.zip") -Force

Write-Host ""
Write-Host "Packages:"
Get-ChildItem $dist -Filter "*.zip" | ForEach-Object {
    $size = [math]::Round($_.Length / 1MB, 1)
    Write-Host ("  {0} ({1} MB)" -f $_.FullName, $size)
}
