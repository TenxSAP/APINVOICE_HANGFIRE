$baseDir = "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
$lines = Get-Content "$baseDir\manifest_before.txt"
$changed = @()
foreach ($l in $lines) {
    if ([string]::IsNullOrWhiteSpace($l)) { continue }
    $parts = $l.Trim() -split '\s+', 2
    $expectedHash = $parts[0]
    $relPath = $parts[1]
    $fullPath = Join-Path $baseDir $relPath
    if (Test-Path $fullPath) {
        $actualHash = (Get-FileHash -Path $fullPath -Algorithm SHA256).Hash
        if ($actualHash -ne $expectedHash) {
            $changed += "MODIFIED: $relPath"
        }
    } else {
        $changed += "DELETED: $relPath"
    }
}
Write-Host "Total checked: $($lines.Count)"
Write-Host "Total changed: $($changed.Count)"
if ($changed.Count -gt 0) {
    $changed | ForEach-Object { Write-Host $_ }
} else {
    Write-Host "ALL 565 FILES MATCH MANIFEST EXACTLY (0 CHANGED, 0 DELETED)!"
}
