@echo off
rem Builds BITS-Autologin.exe with the C# compiler that ships with Windows (.NET Framework 4.x). No installs needed.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -optimize -codepage:65001 -target:winexe -r:System.Security.dll -win32icon:logo.ico -out:BITS-Autologin.exe BITSAutologin.cs
