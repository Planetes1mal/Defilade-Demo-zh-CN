param(
    [string]$TrustedArchive = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\payload.zip'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build')
)

$ErrorActionPreference = 'Stop'
$build = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -Path $build -ItemType Directory -Force | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archivePath = (Resolve-Path -LiteralPath $TrustedArchive).Path
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $descriptor = $archive.GetEntry('payload.json')
    if (!$descriptor -or $descriptor.Length -gt 65536) { throw 'Invalid payload.json.' }
    $manifestReader = [IO.StreamReader]::new($descriptor.Open())
    try { $manifest = $manifestReader.ReadToEnd() | ConvertFrom-Json }
    finally { $manifestReader.Dispose() }
    if ($manifest.schemaVersion -ne 1 -or $manifest.appId -ne 5592220) { throw 'Unexpected payload contract.' }
    $translationFile = if ($archive.GetEntry('defilade_zh/zh-CN.json')) { 'defilade_zh/zh-CN.json' } else { 'defilade_zh/messages_zh_CN.json' }
    if (!$archive.GetEntry($translationFile)) { throw 'Missing translation catalog.' }
    $trustedFiles = [System.Collections.Generic.List[string]]::new()
    foreach ($item in $manifest.files | Sort-Object -Property path) {
        if ($item.path -notmatch '^[A-Za-z0-9/_\.\[\]\-]+$' -or $item.sha256 -notmatch '^[0-9A-Fa-f]{64}$') {
            throw "Invalid trusted entry: $($item.path)"
        }
        $entry = $archive.GetEntry($item.path)
        if (!$entry) { throw "Missing trusted entry: $($item.path)" }
        $inputStream = $entry.Open()
        try { $hash = (Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash.ToLowerInvariant() }
        finally { $inputStream.Dispose() }
        if ($hash -ne $item.sha256) { throw "Trust input hash mismatch: $($item.path)" }
        if ($item.path -ne $translationFile) {
            $trustedFiles.Add(('        {{ "{0}", "{1}" }},' -f $item.path, $hash))
        }
    }
}
finally { $archive.Dispose() }

$trustedSource = Join-Path $build 'TrustedPayload.g.cs'
@(
    'using System;'
    'using System.Collections.Generic;'
    ''
    'internal static class TrustedPayload'
    '{'
    ('    internal const string Version = "{0}";' -f ([Version]::Parse($manifest.version)).ToString(3))
    ('    internal const string TranslationFile = "{0}";' -f $translationFile)
    '    internal static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.Ordinal)'
    '    {'
    $trustedFiles
    '    };'
    '}'
) | Set-Content -LiteralPath $trustedSource -Encoding utf8

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = foreach ($assembly in 'System.Xaml','System.Windows.Forms','System.IO.Compression','System.IO.Compression.FileSystem','System.Web.Extensions','System.Net.Http') {
    "/reference:$framework\$assembly.dll"
}
$references += foreach ($assembly in 'PresentationCore','PresentationFramework','WindowsBase') {
    "/reference:$framework\WPF\$assembly.dll"
}
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
$output = Join-Path $build 'Defilade-Demo-ZH.exe'
& "$framework\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$output" "/resource:$archivePath,DefiladePayload.zip" $references $sources $trustedSource
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-Item -LiteralPath $output | Select-Object Name,Length,FullName
