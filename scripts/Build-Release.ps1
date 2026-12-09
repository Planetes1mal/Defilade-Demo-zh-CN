$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$output = Join-Path $project 'build/release'
Push-Location $project
try {
    & python -I -X utf8 -B scripts/prepare_build.py
    if ($LASTEXITCODE -ne 0) { throw '构建依赖未就绪。' }
    & python -I -X utf8 -B native/full/build_payload.py "$output/payload.zip" `
        --review translations/full-reviewed.json --review translations/style-reviewed.json --review translations/help-reviewed.json `
        --additions translations/full-additions.json --additions translations/style-additions.json --tested-build 27136715 --report build/catalog-report.json
    if ($LASTEXITCODE -ne 0) { throw '未生成补丁。' }
    $report = Get-Content -LiteralPath "$project/build/catalog-report.json" -Raw -Encoding utf8 | ConvertFrom-Json
    if ($report.rejectedReviews.Count -or $report.rejectedAdditions.Count -or $report.pendingWithoutTranslation) {
        throw '译表含待处理条目，详见 build/catalog-report.json。'
    }
    & "$project/installer/Build.ps1" -TrustedArchive "$output/payload.zip" -OutputDirectory "$project/build/compiler"
    if ($LASTEXITCODE -ne 0) { throw '安装器编译失败。' }
    Copy-Item -LiteralPath "$project/build/compiler/Defilade-Demo-ZH.exe" -Destination "$output/Defilade-Demo-ZH.exe"
    $checksums = foreach ($file in 'Defilade-Demo-ZH.exe','payload.zip') {
        $hash = (Get-FileHash -LiteralPath "$output/$file" -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $file"
    }
    [IO.File]::WriteAllLines("$output/SHA256SUMS.txt", [string[]]$checksums)
    $checksums
}
finally { Pop-Location }
