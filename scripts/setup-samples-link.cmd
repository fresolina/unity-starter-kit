@echo off
rem Links the packages' samples into the demo project, so it sees them while Unity still ignores the
rem ~-suffixed folders inside the packages:
rem   project-demo\Assets\_Samples          -> package\Samples~           (Simple GI)
rem   project-demo\Assets\_SamplesRadiosity -> radiosity\package\Samples~ (Precomputed Radiosity)
rem   project-demo\Assets\_SamplesTracedGi  -> traced-surface-gi\package\Samples~ (Traced Surface GI)
rem
rem The links are not committed; run this once after cloning.
rem
rem Directory junctions (mklink /J), not symlinks (/D): a junction needs no elevation and no
rem Developer Mode, and Unity follows it the same way.

setlocal

set "REPO_ROOT=%~dp0.."
set "ASSETS_DIR=%REPO_ROOT%\project-demo\Assets"

if not exist "%ASSETS_DIR%" (
  echo Could not find "%ASSETS_DIR%".
  exit /b 1
)

call :link _Samples "%REPO_ROOT%\package\Samples~" || exit /b 1
call :link _SamplesRadiosity "%REPO_ROOT%\radiosity\package\Samples~" || exit /b 1
call :link _SamplesTracedGi "%REPO_ROOT%\traced-surface-gi\package\Samples~" || exit /b 1
exit /b 0

:link
set "LINK_PATH=%ASSETS_DIR%\%~1"
set "TARGET_PATH=%~2"

if not exist "%TARGET_PATH%" (
  echo Could not find "%TARGET_PATH%".
  exit /b 1
)

if exist "%LINK_PATH%" (
  echo Removing existing "%LINK_PATH%"...
  rmdir "%LINK_PATH%" 2>nul
  if exist "%LINK_PATH%" del "%LINK_PATH%" 2>nul
)

mklink /J "%LINK_PATH%" "%TARGET_PATH%"
if errorlevel 1 (
  echo Failed to create the junction.
  exit /b 1
)

rem Unity would import a .meta for the link itself; the samples keep their own metas inside.
if exist "%LINK_PATH%.meta" del "%LINK_PATH%.meta"

echo Linked project-demo\Assets\%~1 -^> %TARGET_PATH%
exit /b 0
