@echo off
REM Hybrid Power Plant digital twin - starts the local MQTT broker and the SCADA simulator
REM in two windows. Then in Unity: Play > MQTT tab > "MQTT live (SCADA)".
cd /d "%~dp0"
start "MQTT broker :1883" cmd /k python mini_broker.py
timeout /t 2 /nobreak >nul
start "SCADA simulator" cmd /k python scada_simulator.py --speed 60 --start-hour 9
