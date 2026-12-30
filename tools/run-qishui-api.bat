@echo off
pushd "%~dp0qishui-api"
set HOST=127.0.0.1
set PORT=3300
node app.js
popd
