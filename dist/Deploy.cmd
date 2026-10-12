@echo off
rem  Deploys an AirportRunways update the way it must always be done:
rem     1. copy the freshly built files into <profile>\Plugins\AirportRunways\
rem     2. clear the "downloaded from another computer" mark from every copied file
rem
rem  Without step 2 vatSys can fail to load the plugin with
rem     "Could not load file or assembly ... Operation is not supported. (HRESULT: 0x80131515)"
rem  because vatSys.exe.config does not enable <loadFromRemoteSources>.
rem
rem  Usage:
rem      Deploy.cmd                                   (AirportRunways -> ZSHA FIR Shanghai, else first profile)
rem      Deploy.cmd AirportRunways "ZSHA FIR Shanghai"
rem      Deploy.cmd AirportRunways "C:\Users\me\Documents\vatSys Files\Profiles\ZSHA FIR Shanghai"
rem      Deploy.cmd AirportRunways ALL                   (every profile)
setlocal
set PLUGIN=%~1
if "%PLUGIN%"=="" set PLUGIN=AirportRunways
set TARGET=%~2
set HERE=%~dp0

if /I "%TARGET%"=="ALL" (
    echo Deploying %PLUGIN% to every profile ...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install.ps1" -FolderName "%PLUGIN%" -AllProfiles
) else if "%TARGET%"=="" (
    echo Deploying %PLUGIN% ...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install.ps1" -FolderName "%PLUGIN%"
) else (
    echo Deploying %PLUGIN% to "%TARGET%" ...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install.ps1" -FolderName "%PLUGIN%" -Profile "%TARGET%"
)

echo.
pause

