@echo off
setlocal
cd /d "%~dp0"
if not exist "bin\Release\net10.0-windows\ResDock.exe" (
    dotnet build ResDock.csproj -c Release
    if errorlevel 1 (
        echo ResDock needs the .NET 10 SDK to build.
        pause
        exit /b 1
    )
)
start "" "%~dp0bin\Release\net10.0-windows\ResDock.exe"
