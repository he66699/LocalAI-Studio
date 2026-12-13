$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$env:TEMP=(New-Item -Force -Type Directory Studio/.cache/tmp).FullName
$env:TMP=$env:TEMP
$env:npm_config_cache=(New-Item -Force -Type Directory Studio/.cache/npm).FullName
$sdk = Join-Path $PSScriptRoot 'vendor/webview2.zip'
if (!(Test-Path $sdk)) {
    New-Item -Force -ItemType Directory Studio/vendor | Out-Null
    $version = '1.0.2903.40'
    Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg" -OutFile $sdk
}
if ((Get-FileHash $sdk -Algorithm SHA256).Hash -ne 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74') {
    throw 'WebView2 SDK checksum mismatch'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($sdk)
try {
    foreach ($entry in 'lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll','runtimes/win-x64/native/WebView2Loader.dll') {
        $file = $archive.GetEntry($entry)
        [IO.Compression.ZipFileExtensions]::ExtractToFile($file,(Join-Path "$PSScriptRoot/desktop" $file.Name),$true)
    }
} finally { $archive.Dispose() }
if(!(Test-Path Studio/frontend/node_modules/.bin/vite.cmd)){
    npm.cmd ci --prefix Studio/frontend --no-audit --no-fund
    if($LASTEXITCODE){throw 'npm ci failed'}
}
npm.cmd run build --prefix Studio/frontend
if($LASTEXITCODE){throw 'frontend build failed'}
Copy-Item Studio/desktop/Microsoft.Web.WebView2.Core.dll,Studio/desktop/Microsoft.Web.WebView2.WinForms.dll,Studio/desktop/WebView2Loader.dll .
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /target:winexe /platform:x64 /win32manifest:Studio\desktop\Studio.manifest /win32icon:Studio\desktop\LocalAIStudio.ico /resource:Studio\desktop\LocalAIStudio.ico,LocalAIStudio.ico /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll /r:System.Web.Extensions.dll /out:LocalAIStudio.exe Studio\desktop\App.cs
if($LASTEXITCODE){throw 'desktop compilation failed'}
