param([Parameter(Mandatory=$true)][string]$Upstream)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$source = Join-Path (Resolve-Path $Upstream) 'crest/Assets/Crest'
$destination = Join-Path $project 'Assets/Crest'
$failures = @()
$normalizedMetadata = @()
$compatibilityChanges = @()
$knownFftSource = '10670C2B3AD0F95BB97F46C10A4FD58EF9419994EC101CA998779B8F8712E9E4'
$knownFftPort = '53E9A907ED6419A37589D4F6E5D9FFD699F560262AD2144DD17E4B33254CAA0D'
function Get-TextHash([string]$Path) {
    $normalized = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($normalized)))
}
$checked = 0
Get-ChildItem $source -Recurse -File | Where-Object { $_.Extension -in @('.meta','.compute') } | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($source, $_.FullName)
    $target = Join-Path $destination $relative
    if (!(Test-Path -LiteralPath $target)) { $failures += "Missing: $relative" }
    elseif ($_.Extension -eq '.compute') {
        if ((Get-FileHash -LiteralPath $_.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            if (($relative -replace '\\', '/') -eq 'Crest/Shaders/Resources/FFT/FFTSpectrum.compute' -and
                (Get-TextHash $_.FullName) -eq $knownFftSource -and
                (Get-TextHash $target) -eq $knownFftPort) {
                $compatibilityChanges += $relative
            } else {
                $failures += "Compute changed: $relative"
            }
        }
    }
    else {
        $original = [IO.File]::ReadAllText($_.FullName)
        $current = [IO.File]::ReadAllText($target)
        $originalGuid = [regex]::Match($original, '(?m)^guid: ([a-f0-9]{32})\s*$').Groups[1].Value
        $currentGuid = [regex]::Match($current, '(?m)^guid: ([a-f0-9]{32})\s*$').Groups[1].Value
        if (!$originalGuid -or $originalGuid -ne $currentGuid) { $failures += "GUID changed: $relative" }
        if ((Get-FileHash -LiteralPath $_.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            $normalizedMetadata += $relative
        }
    }
    $checked++
}
$report = [ordered]@{
    check='Original asset GUIDs, compute shader bytes and recorded compatibility change'
    checked=$checked
    status=$(if ($failures.Count) {'FAILED'} else {'PASSED'})
    failures=$failures
    changedMetadata=$normalizedMetadata
    compatibilityChanges=$compatibilityChanges
    limitation='The recorded FFT compatibility change is checked by its line-ending-normalized SHA-256. Verify-Source.ps1 checks strict byte preservation. Neither check establishes feature acceptance.'
}
$report | ConvertTo-Json -Depth 5
if ($failures.Count) { exit 1 }
