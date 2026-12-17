param(
    [string]$SourceBranch = "main"
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Push-Location $RepoRoot

try {
    $ref = $SourceBranch
    git rev-parse --verify $ref 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        $ref = "origin/$SourceBranch"
        git rev-parse --verify $ref 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Branch '$SourceBranch' or 'origin/$SourceBranch' not found."
        }
    }

    $targets = @(
        (Join-Path $RepoRoot "windows\wwwroot"),
        (Join-Path $RepoRoot "android\www")
    )

    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("mototalkie-pwa-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

    try {
        $archivePath = Join-Path $tempDir "pwa.tar"
        git archive --format=tar --output=$archivePath $ref index.html manifest.webmanifest sw.js icon.svg icon-180.png icon-192.png icon-512.png vendor
        if ($LASTEXITCODE -ne 0) { throw "git archive failed from $ref" }

        $extractDir = Join-Path $tempDir "out"
        New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
        tar -xf $archivePath -C $extractDir
        if ($LASTEXITCODE -ne 0) { throw "tar extraction failed" }

        foreach ($dest in $targets) {
            if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
            New-Item -ItemType Directory -Force -Path $dest | Out-Null
            Copy-Item -Recurse -Force (Join-Path $extractDir "*") $dest
            Write-Host "Synced PWA assets from $ref -> $dest"
        }
    }
    finally {
        if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
    }
}
finally {
    Pop-Location
}
