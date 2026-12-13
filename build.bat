@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:NAudio.dll /win32manifest:app.manifest /out:DualListen.exe DualListen.cs
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)
echo Built DualListen.exe
