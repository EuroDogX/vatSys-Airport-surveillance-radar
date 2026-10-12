@echo off
rem  Clears the "downloaded from another computer" mark (MOTW) from the plugin files next to this
rem  script (or from the path given as the first argument), so vatSys can load them.
rem
rem  vatSys.exe.config does not enable <loadFromRemoteSources>, so a blocked plugin DLL fails with
rem  "Could not load file or assembly ... Operation is not supported. (HRESULT: 0x80131515)".
rem
rem  Usage:
rem      Unblock.cmd
rem      Unblock.cmd "C:\Users\me\Documents\vatSys Files\Profiles\ZSHA FIR Shanghai\Plugins\AirportRunways"
setlocal
if "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0unblock.ps1"
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0unblock.ps1" -Path "%~1"
)
echo.
pause

