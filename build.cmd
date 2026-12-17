@echo off
rem Rebuilds "Poe2 Caps+scroll tool.exe" with the C# compiler that ships with Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe "/out:Poe2 Caps+scroll tool.exe" /win32icon:app.ico /win32manifest:app.manifest /r:System.Windows.Forms.dll /r:System.Drawing.dll Poe2CapsScrollTool.cs
