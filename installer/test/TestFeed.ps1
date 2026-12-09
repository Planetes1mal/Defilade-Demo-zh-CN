param([string]$MetadataRepository)

$ErrorActionPreference = 'Stop'
$project = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$installer = Join-Path $project 'installer'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = foreach ($assembly in 'System.Net.Http','System.IO.Compression','System.Web.Extensions') {
    "/reference:$framework\$assembly.dll"
}
$executable = Join-Path $project 'build/compiler/FeedTests.exe'
& "$framework\csc.exe" /nologo /codepage:65001 /platform:x64 "/out:$executable" "/resource:$project\build\release\payload.zip,DefiladePayload.zip" $references `
    "$PSScriptRoot\FeedTests.cs" "$installer\ReleaseFeed.cs" "$installer\InstallerCore.cs" `
    "$installer\FileTransaction.cs" "$installer\CatalogUpdate.cs" "$project\build\compiler\TrustedPayload.g.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $executable (Join-Path $project 'build/release/payload.zip') (Join-Path $project 'build/compiler')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($MetadataRepository) {
    & $executable --live $MetadataRepository
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
