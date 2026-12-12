param(
    [string]$OutputDirectory = $PSScriptRoot
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$manager = Join-Path (Split-Path $PSScriptRoot -Parent) "Manager"
$compiler = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
Push-Location $manager
try {
    & $compiler /nologo /utf8output /optimize+ /win32icon:LocalAI-terminal.ico `
        /target:winexe /platform:x64 /codepage:65001 `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
        /out:LocalAIStudio.exe Manager.cs Manager.Runtime.cs Manager.Features.cs Manager.Validation.cs
    if ($LASTEXITCODE -ne 0) {
        throw "C# compilation failed: $LASTEXITCODE"
    }
}
finally {
    Pop-Location
}

$exe = Join-Path $OutputDirectory "LocalAIStudio.exe"
$zip = Join-Path $OutputDirectory "LocalAIStudio-windows-x64.zip"
Copy-Item (Join-Path $manager "LocalAIStudio.exe") $exe -Force
Compress-Archive -LiteralPath $exe -DestinationPath $zip -Force
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash
$exeHash = (Get-FileHash $exe -Algorithm SHA256).Hash
"LocalAIStudio.exe  $exeHash" | Set-Content (Join-Path $OutputDirectory "checksums.txt")
"LocalAIStudio-windows-x64.zip  $zipHash" | Add-Content (Join-Path $OutputDirectory "checksums.txt")
Write-Host "Built $exe"
