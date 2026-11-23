@echo off
rem Links project-demo\Assets\_Samples to package\Samples~ so the demo project sees the package's
rem samples while Unity still ignores the ~-suffixed folder inside the package.
rem
rem The link is not committed; run this once after cloning.
rem
rem A directory junction (mklink /J), not a symlink (/D): a junction needs no elevation and no
rem Developer Mode, and Unity follows it the same way.

setlocal

set "REPO_ROOT=%~dp0.."
set "ASSETS_DIR=%REPO_ROOT%\project-demo\Assets"
set "LINK_NAME=_Samples"
set "LINK_PATH=%ASSETS_DIR%\%LINK_NAME%"
set "TARGET_PATH=%REPO_ROOT%\package\Samples~"

if not exist "%ASSETS_DIR%" (
  echo Could not find "%ASSETS_DIR%".
  exit /b 1
)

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

echo Linked project-demo\Assets\_Samples -^> package\Samples~
