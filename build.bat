@echo off
setlocal
echo Building Antigravity TTS Portable Controller from open source (src\TTS_Control.cs)...

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [ERROR] Built-in .NET Framework 4.x compiler csc.exe not found.
    pause
    exit /b 1
)

"%CSC%" /nologo /target:winexe /optimize+ /out:"%~dp0TTS_Control.exe" ^
    /r:System.Windows.Forms.dll ^
    /r:System.Drawing.dll ^
    /r:System.IO.Compression.FileSystem.dll ^
    /r:System.dll ^
    "%~dp0src\TTS_Control.cs"

if errorlevel 1 (
    echo [ERROR] Build failed.
    pause
    exit /b 1
)

echo [OK] Successfully built TTS_Control.exe
for %%I in ("%~dp0TTS_Control.exe") do echo Size: %%~zI bytes
certutil -hashfile "%~dp0TTS_Control.exe" SHA256
