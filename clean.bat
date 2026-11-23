@echo off
cd /d "%~dp0"
echo Cleaning all build caches and temporary files...
if exist "ZapretGUI\bin" rd /s /q "ZapretGUI\bin"
if exist "ZapretGUI\obj" rd /s /q "ZapretGUI\obj"
if exist "ZapretGUI.Tests\bin" rd /s /q "ZapretGUI.Tests\bin"
if exist "ZapretGUI.Tests\obj" rd /s /q "ZapretGUI.Tests\obj"
if exist "ZapretDesktop_old.exe" del /f /q "ZapretDesktop_old.exe" >nul 2>&1
for /d /r . %%d in (__pycache__) do @if exist "%%d" rd /s /q "%%d" 2>nul
echo [SUCCESS] Source code repository cleaned. Ready for AI inspection or GitHub.
