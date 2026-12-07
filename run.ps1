# OptiAssist PowerShell Bootstrapper (`irm <url> | iex`)
# Downloads only the required OptiAssist runtime files (OptiAssist.exe, Config/,
# and license notices) directly from the GitHub main branch, verifies every file's
# SHA-256 checksum against runtime-manifest.sha256, launches OptiAssist in
# --portable mode as Administrator, and cleans up temporary files on exit.

if ($PSVersionTable.PSVersion.Major -lt 5) {
    throw 'OptiAssist requires Windows PowerShell 5.1 or PowerShell 7+.'
}

$ErrorActionPreference = 'Stop'

$RepoRawBase = 'https://raw.githubusercontent.com/jvfigueiro/optiassist/main'
$CacheBust   = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$ManifestUrl = "$RepoRawBase/runtime-manifest.sha256?t=$CacheBust"

$WorkDir = Join-Path $env:TEMP ('OptiAssist_' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$ExePath = Join-Path $WorkDir 'OptiAssist.exe'

try {
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    } catch { }

    $ProgressPreference = 'SilentlyContinue'
    New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null

    Write-Host ''
    Write-Host '  OptiAssist — Portable Bootstrapper (GitHub main)' -ForegroundColor Cyan
    Write-Host '  Fetching runtime manifest...' -ForegroundColor Gray

    $headers = @{ 'Cache-Control' = 'no-cache' }
    $manifestRaw = Invoke-RestMethod -Uri $ManifestUrl -Headers $headers -TimeoutSec 20

    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($line in ($manifestRaw -split "`r?`n")) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed.StartsWith('#')) { continue }
        if ($trimmed -match '^([0-9a-fA-F]{64})\s+(.+)$') {
            $entries.Add([PSCustomObject]@{
                Hash = $matches[1].ToLowerInvariant()
                Path = $matches[2].Trim().Replace('\', '/')
            })
        }
    }

    if ($entries.Count -eq 0) {
        throw 'Runtime manifest is empty or invalid.'
    }

    Write-Host "  Downloading and verifying $($entries.Count) runtime files..." -ForegroundColor Cyan

    $pool = [RunspaceFactory]::CreateRunspacePool(1, 6)
    $pool.Open()
    $jobs = New-Object System.Collections.Generic.List[object]

    $workerScript = {
        param($BaseUrl, $WorkRoot, $RelPath, $ExpectedHash, $Bust)
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

        $dest = Join-Path $WorkRoot ($RelPath.Replace('/', '\'))
        $parent = Split-Path -Parent $dest
        if (-not [string]::IsNullOrEmpty($parent) -and -not (Test-Path -LiteralPath $parent)) {
            [System.IO.Directory]::CreateDirectory($parent) | Out-Null
        }

        $segments = ($RelPath -split '/') | ForEach-Object { [Uri]::EscapeDataString($_) }
        $url = $BaseUrl + '/' + ($segments -join '/') + "?t=$Bust"

        $lastErr = $null
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try {
                $wc = New-Object System.Net.WebClient
                $wc.Headers.Add('User-Agent', 'OptiAssist-Bootstrapper/1.0')
                $wc.Headers.Add('Cache-Control', 'no-cache')
                $wc.DownloadFile($url, $dest)
                $wc.Dispose()

                $sha = [System.Security.Cryptography.SHA256]::Create()
                try {
                    $fs = [System.IO.File]::OpenRead($dest)
                    try {
                        $bytes = $sha.ComputeHash($fs)
                    } finally {
                        $fs.Dispose()
                    }
                } finally {
                    $sha.Dispose()
                }
                $actual = ([BitConverter]::ToString($bytes)).Replace('-', '').ToLowerInvariant()
                if ($actual -ne $ExpectedHash) {
                    throw "SHA-256 mismatch for $RelPath (expected $ExpectedHash, got $actual)"
                }
                return $true
            } catch {
                $lastErr = $_
                Start-Sleep -Milliseconds (300 * $attempt)
            }
        }
        throw "Failed to download $RelPath : $($lastErr.Exception.Message)"
    }

    try {
        foreach ($entry in $entries) {
            $ps = [PowerShell]::Create()
            $ps.RunspacePool = $pool
            [void]$ps.AddScript($workerScript).AddArgument($RepoRawBase).AddArgument($WorkDir).AddArgument($entry.Path).AddArgument($entry.Hash).AddArgument($CacheBust)
            $jobs.Add([PSCustomObject]@{
                Pipe   = $ps
                Handle = $ps.BeginInvoke()
                Path   = $entry.Path
            })
        }

        foreach ($job in $jobs) {
            try {
                [void]$job.Pipe.EndInvoke($job.Handle)
            } finally {
                $job.Pipe.Dispose()
            }
        }
    } finally {
        $pool.Close()
        $pool.Dispose()
    }

    if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
        throw "OptiAssist.exe was not found in $WorkDir"
    }

    Get-ChildItem -LiteralPath $WorkDir -Recurse -File | Unblock-File -ErrorAction SilentlyContinue

    Write-Host '  Integrity verified. Launching OptiAssist (--portable)...' -ForegroundColor Green
    Start-Process -FilePath $ExePath -ArgumentList '--portable' -WorkingDirectory $WorkDir -Verb RunAs -Wait
}
finally {
    if (Test-Path -LiteralPath $WorkDir) {
        Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
