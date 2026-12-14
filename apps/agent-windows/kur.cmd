@echo off
rem Uzak Ekran ajanini kurar/gunceller (yonetici izni ister). Ayrinti: kur.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0kur.ps1" %*
pause
