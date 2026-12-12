@echo off
setlocal
cd /d "%~dp0"
if not exist "%CD%\.build" mkdir "%CD%\.build"
set "TEMP=%CD%\.build"
set "TMP=%CD%\.build"
set "cc=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%cc%" set "cc=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%cc%" /nologo /utf8output /optimize+ /win32icon:LocalAI-terminal.ico /target:winexe /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:LocalAIManager.exe Manager.cs Manager.Runtime.cs Manager.Features.cs Manager.Validation.cs
if errorlevel 1 goto fail
"..\Basalt\python\python.exe" -X utf8 -B test_gateway.py
if errorlevel 1 goto fail
echo Build and gateway tests passed.
if /i not "%~1"=="--ci" pause
exit /b 0
:fail
echo Build or test failed. See diagnostics above.
if /i not "%~1"=="--ci" pause
exit /b 1
