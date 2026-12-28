@echo off
setlocal
cd /d "%~dp0"

echo ============================================================
echo  MeshCore Tracker - Diagnostica BSOD Windows
echo ============================================================
echo.
echo STOP CODE: annotare il codice mostrato nella schermata blu.
echo.
echo Dump disponibili:
if exist "%SystemRoot%\MEMORY.DMP" (
  dir "%SystemRoot%\MEMORY.DMP"
) else (
  echo MEMORY.DMP non trovato.
)

echo.
if exist "%SystemRoot%\Minidump" (
  dir /o-d "%SystemRoot%\Minidump\*.dmp"
) else (
  echo Cartella Minidump non trovata.
)

echo.
echo Ultimi eventi BugCheck (se disponibili):
wevtutil qe System /q:"*[System[(EventID=1001)]]" /c:5 /rd:true /f:text 2>nul

echo.
echo Copiare STOP CODE e nome dell'eventuale driver .sys per l'analisi.
pause
