@echo off
chcp 65001 >nul
echo ========================================================
echo   Spotify Lyrics Overlay v1.0.0 - Build
echo ========================================================
echo.

set "OUT_DIR=%~dp0Release"
if not exist "%OUT_DIR%" mkdir "%OUT_DIR%"

echo [1/3] Locating Visual Studio C++ Build Tools...
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" goto NO_VS

for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS_PATH=%%i"
if "%VS_PATH%"=="" goto NO_VS

call "%VS_PATH%\VC\Auxiliary\Build\vcvars64.bat" >nul

echo [2/3] Compiling C++ SMTC Backend (SmtcReader.exe)...
cl.exe /nologo /std:c++17 /EHsc /O2 /utf-8 "%~dp0BackendCpp\SmtcReader.cpp" windowsapp.lib /Fe:"%OUT_DIR%\SmtcReader.exe" /Fo:"%OUT_DIR%\SmtcReader.obj"
if errorlevel 1 goto CPP_FAIL
del "%OUT_DIR%\SmtcReader.obj" >nul 2>&1
echo       OK - SmtcReader.exe built.
echo.

echo [3/3] Building C# WPF Frontend (SpotifyLyricsIsland.exe)...
set "DOTNET_EXE=dotnet"
where dotnet >nul 2>&1
if errorlevel 1 set "DOTNET_EXE=C:\Program Files\dotnet\dotnet.exe"

if not exist "%DOTNET_EXE%" (
    where dotnet >nul 2>&1
    if errorlevel 1 goto NO_DOTNET
)

"%DOTNET_EXE%" publish "%~dp0FrontendCSharp\SpotifyLyricsIsland.csproj" -c Release -r win-x64 --self-contained false -o "%OUT_DIR%"
if errorlevel 1 goto CS_FAIL

echo.
echo ========================================================
echo   BUILD SUCCEEDED! (v1.0.0)
echo   Run: %OUT_DIR%\SpotifyLyricsIsland.exe
echo ========================================================
pause
exit /b 0

:NO_VS
echo [ERROR] Visual Studio C++ Build Tools not found!
pause
exit /b 1

:CPP_FAIL
echo [ERROR] C++ compilation failed!
pause
exit /b 1

:NO_DOTNET
echo [ERROR] dotnet.exe not found! Please install .NET 8.0 SDK (x64):
echo https://dotnet.microsoft.com/download/dotnet/8.0
pause
exit /b 1

:CS_FAIL
echo.
echo [ERROR] C# build failed! Please check the error message above.
pause
exit /b 1
