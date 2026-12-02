param(
    [Parameter(Mandatory)][string]$InputExe,
    [Parameter(Mandatory)][string]$OutputExe,
    [Parameter(Mandatory)][string]$DarnerCoreManifestDir
)

$ErrorActionPreference = 'Stop'
$bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $InputExe).Path)
$pe = [BitConverter]::ToInt32($bytes, 0x3c)
if ([BitConverter]::ToUInt32($bytes, $pe) -ne 0x4550) { throw 'Expected a Windows PE executable.' }
$sectionCount = [BitConverter]::ToUInt16($bytes, $pe + 6)
$sectionTable = $pe + 24 + [BitConverter]::ToUInt16($bytes, $pe + 20)
$ascii = [Text.Encoding]::ASCII
$manifestPath = [IO.Path]::GetFullPath($DarnerCoreManifestDir)
$suffix = '\crates\darner-core'
if (!$manifestPath.EndsWith($suffix, [StringComparison]::OrdinalIgnoreCase) -or
    $ascii.GetString($ascii.GetBytes($manifestPath)) -cne $manifestPath) {
    throw 'Expected the ASCII CARGO_MANIFEST_DIR of the darner-core crate.'
}

# Preserve the pointer and byte length of Darner's compiled workspace string.
# Runtime paths are still checked for .darner-root on their ancestors.
$rootLength = $manifestPath.Length - $suffix.Length
$neutral = 'C:\GGAA-' + ('_' * ($rootLength - 'C:\GGAA-'.Length)) + $suffix
$raw = $ascii.GetString($bytes)
$offset = $raw.IndexOf($manifestPath, [StringComparison]::Ordinal)
if ($offset -lt 0 -or $raw.IndexOf($manifestPath, $offset + $manifestPath.Length, [StringComparison]::Ordinal) -ge 0) {
    throw 'Expected one compiled workspace string.'
}
$inReadOnlyData = $false
for ($i = 0; $i -lt $sectionCount; $i++) {
    $entry = $sectionTable + 40 * $i
    if ($ascii.GetString($bytes, $entry, 8).Trim([char]0) -cne '.rdata') { continue }
    $first = [BitConverter]::ToUInt32($bytes, $entry + 20)
    $size = [BitConverter]::ToUInt32($bytes, $entry + 16)
    $inReadOnlyData = $offset -ge $first -and $offset + $manifestPath.Length -le $first + $size
}
if (!$inReadOnlyData -or $neutral.Length -ne $manifestPath.Length) { throw 'The workspace string is outside .rdata or has an unexpected length.' }
$ascii.GetBytes($neutral).CopyTo($bytes, $offset)
[IO.File]::WriteAllBytes($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputExe), $bytes)
