@echo off
chcp 65001 >nul
rem Paleidžia LtSqlStudio ir po kelių sekundžių atidaro naršyklę.
rem Prieš tai paleiskite MySQL (XAMPP valdymo skydelyje prie „MySQL“ spauskite „Start“).
cd /d "%~dp0LtSqlStudio"
start "" cmd /c "timeout /t 8 >nul & start http://localhost:5080"
dotnet run
pause
