@echo off
rem Build with the C# compiler bundled with Windows (.NET Framework 4), nothing to install.
rem On first run without bin\cameras.ini the program opens its settings window.
cd /d "%~dp0"
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /win32icon:src\app.ico /win32manifest:src\app.manifest /out:bin\CctvViewer.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Numerics.dll src\*.cs || exit /b 1
echo OK: bin\CctvViewer.exe
