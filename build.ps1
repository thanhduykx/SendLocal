# Builds the single-file SendLocal.exe. The .NET runtime is included, so the target PC needs nothing installed.
# ContinuousIntegrationBuild keeps this PC's folder names out of the exe.
param([string]$OutputFolder = (Join-Path $PSScriptRoot 'publish'))
$ErrorActionPreference = 'Stop'

dotnet publish (Join-Path $PSScriptRoot 'src/SendLocal.App') `
    --configuration Release --runtime win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=embedded `
    -p:ContinuousIntegrationBuild=true `
    --output $OutputFolder
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
