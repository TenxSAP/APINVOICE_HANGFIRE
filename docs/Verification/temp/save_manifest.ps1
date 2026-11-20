$baseDir = "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
$files = Get-ChildItem -Path $baseDir -Recurse -File | Where-Object { 
    $_.FullName -notmatch '\\(bin|obj|packages|\.vs)\\' 
}
$lines = @()
foreach ($f in $files) {
    $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash
    $rel = $f.FullName.Substring($baseDir.Length).TrimStart('\')
    $lines += "$hash  $rel"
}
$lines | Out-File -FilePath (Join-Path $baseDir "manifest_step1_before.txt") -Encoding utf8
Write-Host "Recorded $($lines.Count) files in manifest_step1_before.txt"
