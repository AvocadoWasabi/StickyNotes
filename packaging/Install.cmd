@echo off
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -ChooseDirectory
if errorlevel 1 (
  echo Installation failed. See the message above.
  pause
  exit /b 1
)
pause
