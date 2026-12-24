@echo off
setlocal
cd /d "%~dp0"
title DeskPip builder

rem Uses the C# compiler that already ships with Windows (.NET Framework 4.8). Nothing to install.
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Could not find the .NET Framework 4 compiler on this PC.
  echo Turn on ".NET Framework 4.8 Advanced Services" in "Turn Windows features on or off" and try again.
  pause
  exit /b 1
)

rem If Pip is already running, close it so the exe can be replaced.
taskkill /im DeskPip.exe /f >nul 2>&1

rem Find Windows' speech library (it lives in the .NET assembly cache, not next to the compiler).
set "SPEECH="
for /f "delims=" %%F in ('dir /s /b "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Speech\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
if not defined SPEECH for /f "delims=" %%F in ('dir /s /b "%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"
if not defined SPEECH for /f "delims=" %%F in ('dir /s /b "%WINDIR%\assembly\GAC_MSIL\System.Speech\System.Speech.dll" 2^>nul') do set "SPEECH=%%F"

set "VOICEFLAGS=/define:NOVOICE"
if defined SPEECH (
  set VOICEFLAGS=/r:"%SPEECH%"
  echo Using speech library: %SPEECH%
) else (
  echo WARNING: Windows speech library not found. Building without voice ^(typing still works^).
)

rem Optional: Windows media sessions (lets Pip see what's playing in browser tabs).
set "WINRT="
set "WM=%WINDIR%\System32\WinMetadata"
set "RT="
for /f "delims=" %%F in ('dir /s /b "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\System.Runtime.dll" 2^>nul') do set "RT=%%F"
if exist "%WM%\Windows.Media.winmd" if exist "%WM%\Windows.Foundation.winmd" if defined RT set WINRT=/define:GSMTC /r:"%WM%\Windows.Media.winmd" /r:"%WM%\Windows.Foundation.winmd" /r:"%RT%"

rem Optional (v5): Windows UI Automation (lets Pip read the text on your screen and press call buttons).
set "UIA="
set "UIAC=" & set "UIAT=" & set "WB="
for /f "delims=" %%F in ('dir /s /b "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\UIAutomationClient\UIAutomationClient.dll" 2^>nul') do set "UIAC=%%F"
for /f "delims=" %%F in ('dir /s /b "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\UIAutomationTypes\UIAutomationTypes.dll" 2^>nul') do set "UIAT=%%F"
for /f "delims=" %%F in ('dir /s /b "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\WindowsBase.dll" 2^>nul') do set "WB=%%F"
if defined UIAC if defined UIAT if defined WB set UIA=/define:UIA /r:"%UIAC%" /r:"%UIAT%" /r:"%WB%"

set FLAGS=/nologo /target:winexe /optimize+ /platform:anycpu /out:DeskPip.exe /win32icon:pip.ico /win32manifest:app.manifest /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll

echo Building DeskPip.exe ...
set "BUILT="
rem Try the richest build first, then drop optional parts one by one.
if defined WINRT if defined UIA (
  "%CSC%" %FLAGS% %VOICEFLAGS% %WINRT% %UIA% src\*.cs > "%TEMP%\deskpip_build.log" 2>&1
  if not errorlevel 1 (
    set "BUILT=1"
    echo Media-session support: on ^(Pip can see music playing in browser tabs^)
    echo Screen reading + call buttons: on ^(UI Automation^)
  )
)
if not defined BUILT if defined UIA (
  "%CSC%" %FLAGS% %VOICEFLAGS% %UIA% src\*.cs > "%TEMP%\deskpip_build.log" 2>&1
  if not errorlevel 1 (
    set "BUILT=1"
    echo Screen reading + call buttons: on ^(UI Automation^). Media-session support: off
  )
)
if not defined BUILT if defined WINRT (
  "%CSC%" %FLAGS% %VOICEFLAGS% %WINRT% src\*.cs > "%TEMP%\deskpip_build.log" 2>&1
  if not errorlevel 1 (
    set "BUILT=1"
    echo Media-session support: on. Screen reading + call buttons: off ^(UI Automation not available^)
  ) else (
    echo Optional parts not available on this PC, building the basic version...
  )
)
if not defined BUILT (
  "%CSC%" %FLAGS% %VOICEFLAGS% src\*.cs
  if errorlevel 1 (
    echo.
    echo Build failed. Scroll up for the error.
    pause
    exit /b 1
  )
)

rem Start Menu shortcut so you can launch Pip by searching "DeskPip".
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Programs')+'\DeskPip.lnk');" ^
  "$s.TargetPath='%~dp0DeskPip.exe'; $s.WorkingDirectory='%~dp0'; $s.IconLocation='%~dp0DeskPip.exe,0'; $s.Description='DeskPip desk buddy'; $s.Save()" >nul 2>&1

echo.
echo Done! Starting Pip... look at your taskbar.
start "" "%~dp0DeskPip.exe"
timeout /t 3 >nul
