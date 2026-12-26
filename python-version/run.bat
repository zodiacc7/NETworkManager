@echo off
chcp 65001 >nul
echo ===================================================
echo   NETworkManager Pro - Port Scanner ^& Proxy Tester
echo ===================================================
pip install -r requirements.txt
start "" http://127.0.0.1:8000
python serve.py --host 127.0.0.1 --port 8000
pause
