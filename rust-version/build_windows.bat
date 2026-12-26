@echo off
chcp 65001 >nul
echo ===============================================================
echo   Building NETworkManager-Pro.exe from Rust Source
echo ===============================================================
cargo build --release
copy /Y target\release\NETworkManager-Pro.exe .\NETworkManager-Pro.exe
echo Done! NETworkManager-Pro.exe is ready.
pause
