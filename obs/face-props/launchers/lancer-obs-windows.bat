@echo off
rem Lance OBS avec --enable-media-stream (camera autorisee dans les sources Navigateur).

tasklist /FI "IMAGENAME eq obs64.exe" 2>nul | find /I "obs64.exe" >nul
if not errorlevel 1 (
  echo OBS est deja ouvert.
  echo Fermez-le completement, puis relancez ce fichier.
  pause
  exit /b 1
)

set "OBSDIR=%ProgramFiles%\obs-studio\bin\64bit"
if not exist "%OBSDIR%\obs64.exe" set "OBSDIR=%ProgramFiles(x86)%\obs-studio\bin\64bit"
if not exist "%OBSDIR%\obs64.exe" (
  echo OBS est introuvable dans Program Files.
  echo Installez OBS Studio depuis obsproject.com, ou ajoutez --enable-media-stream
  echo a la cible du raccourci dOBS ^(clic droit, Proprietes, Cible^).
  pause
  exit /b 1
)

rem OBS doit demarrer depuis son propre dossier, sinon il ne trouve pas ses fichiers.
start "" /D "%OBSDIR%" "%OBSDIR%\obs64.exe" --enable-media-stream
