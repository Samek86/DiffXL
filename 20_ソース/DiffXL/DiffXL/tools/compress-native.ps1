param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Dest
)
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $Dest
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
$srcInfo = Get-Item $Source
if ((Test-Path $Dest) -and (Get-Item $Dest).LastWriteTimeUtc -ge $srcInfo.LastWriteTimeUtc) {
    exit 0
}
$in = [IO.File]::OpenRead($Source)
try {
    $out = [IO.File]::Create($Dest)
    try {
        $gz = New-Object IO.Compression.GZipStream($out, [IO.Compression.CompressionLevel]::Optimal)
        try { $in.CopyTo($gz) } finally { $gz.Dispose() }
    } finally { $out.Dispose() }
} finally { $in.Dispose() }
[IO.File]::WriteAllText("$Dest.len", $srcInfo.Length.ToString([Globalization.CultureInfo]::InvariantCulture))
