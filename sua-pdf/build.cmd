@echo off
rem Builds SuaPDF.exe with the C# compiler that is part of every Windows 10. Nothing has to be installed.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Khong thay trinh bien dich: %CSC%
  exit /b 1
)
if not exist dist mkdir dist
"%CSC%" /nologo /target:winexe /platform:x86 /optimize+ /warnaserror+ /codepage:65001 ^
  /out:dist\SuaPDF.exe /win32icon:src\SuaPDF.ico /win32manifest:src\app.manifest ^
  /resource:src\Data\fontdata.txt,fontdata.txt ^
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /recurse:src\Core\*.cs /recurse:src\Render\*.cs /recurse:src\UI\*.cs src\Program.cs src\AssemblyInfo.cs
if errorlevel 1 exit /b 1
if exist lib\pdfium.dll copy /y lib\pdfium.dll dist\ >nul
if not exist dist\pdfium.dll echo Can them pdfium.dll ban x86 vao thu muc dist, xem README.md.
echo Xong: %~dp0dist\SuaPDF.exe
