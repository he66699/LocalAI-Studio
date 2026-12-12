param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "release")
)

$ErrorActionPreference = "Stop"
$parts = Get-ChildItem (Join-Path $PSScriptRoot "parts/LocalAIStudio-windows-x64.zip.b64.part*") |
    Sort-Object Name
if ($parts.Count -ne 4) {
    throw "Expected four EXE parts, found $($parts.Count)."
}

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$encoded = ($parts | ForEach-Object { Get-Content -Raw $_.FullName }).Trim()
$zip = Join-Path $OutputDirectory "LocalAIStudio-windows-x64.zip"
[IO.File]::WriteAllBytes($zip, [Convert]::FromBase64String($encoded))

$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash
if ($zipHash -ne "BA940B34FEAA8811FE21F6C8EB73D5636F1D67426F74E9FFDE48DFC01BD7983B") {
    throw "ZIP checksum mismatch: $zipHash"
}

$unpacked = Join-Path $OutputDirectory "unpacked"
Expand-Archive -LiteralPath $zip -DestinationPath $unpacked -Force
$exe = Join-Path $unpacked "LocalAIStudio.exe"
$exeHash = (Get-FileHash $exe -Algorithm SHA256).Hash
if ($exeHash -ne "AD7B74A50E4BAC9199F5A8321F8901D64A093B94A70EBC7CFBE273F42D0F6769") {
    throw "EXE checksum mismatch: $exeHash"
}
Write-Host "Verified $exe"
