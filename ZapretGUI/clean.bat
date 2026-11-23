@echo off
cd /d "%~dp0"
echo Cleaning build cache...
if exist "bin" rd /s /q "bin"
if exist "obj" rd /s /q "obj"
echo [SUCCESS] Build cache cleaned. Project size is minimal.
