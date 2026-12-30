@echo off
setlocal
where node >nul 2>nul || (echo [X] Node.js 18+ is required. & exit /b 1)
where git >nul 2>nul || (echo [X] Git is required to clone qishui-api. Or download ZIP from https://github.com/guowenye/qishui-api to "%~dp0qishui-api" & exit /b 1)
if exist "%~dp0qishui-api\.git" (
    git -C "%~dp0qishui-api" pull --ff-only
) else (
    git clone --depth 1 https://github.com/guowenye/qishui-api "%~dp0qishui-api"
)
if errorlevel 1 (echo [X] Failed to clone/update qishui-api. & exit /b 1)
pushd "%~dp0qishui-api"
call npm ci --ignore-scripts
set HOST=127.0.0.1
set PORT=3300
popd
echo [OK] Service is ready. Run tools\run-qishui-api.bat to start.
