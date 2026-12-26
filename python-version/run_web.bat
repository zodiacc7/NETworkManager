@echo off
chcp 65001 >nul
echo ===============================================================
echo   NETworkManager Pro - Web Dashboard Edition
echo   (loopback-only by default; set NETWORKMANAGER_API_TOKEN for remote use)
echo ===============================================================
pip install -r requirements.txt
start "" http://127.0.0.1:8000
python serve.py --host 127.0.0.1 --port 8000
pause
