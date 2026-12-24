@echo off
rem Removes everything DeskPip added to your PC. Delete this folder afterwards.
taskkill /im DeskPip.exe /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v DeskPip /f >nul 2>&1
del "%APPDATA%\Microsoft\Windows\Start Menu\Programs\DeskPip.lnk" >nul 2>&1
rmdir /s /q "%APPDATA%\DeskPip" >nul 2>&1
echo DeskPip removed (auto-start, Start Menu shortcut and settings). You can now delete this folder.
pause
