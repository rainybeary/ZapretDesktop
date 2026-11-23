@echo off
cd /d "%~dp0"
echo [1/3] Packing payloads (zapret + tgproxy)...
powershell -ExecutionPolicy Bypass -File pack_payload.ps1
if %ERRORLEVEL% neq 0 (
    echo [ERROR] pack_payload.ps1 failed!
    exit /b %ERRORLEVEL%
)

echo [2/3] Publishing single-file self-contained executable...
dotnet publish ZapretGUI.csproj -c Release -o ..\Release
if %ERRORLEVEL% neq 0 (
    echo [ERROR] dotnet publish failed!
    exit /b %ERRORLEVEL%
)

echo [3/3] Synchronizing binaries...
if exist "..\Release\ZapretDesktop.exe" (
    copy /y "..\Release\ZapretDesktop.exe" "..\ZapretDesktop.exe" >nul 2>&1
    if exist "..\ZapretUI" copy /y "..\Release\ZapretDesktop.exe" "..\ZapretUI\ZapretDesktop.exe" >nul 2>&1
)

echo [SUCCESS] Single-file publish completed: ..\Release\ZapretDesktop.exe
