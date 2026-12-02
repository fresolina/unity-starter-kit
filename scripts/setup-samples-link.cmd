@echo off
rem Links project-demo\Assets\_Samples\<package> to packages\<package>\Samples~ for every package that
rem has samples, so the demo project sees them while Unity still ignores the ~-suffixed folders inside
rem the packages.
rem
rem The links are not committed; run this once after cloning, and again when a package gets its first
rem samples.
rem
rem Directory junctions (mklink /J), not symlinks (/D): a junction needs no elevation and no Developer
rem Mode, and Unity follows it the same way.

setlocal enabledelayedexpansion

set "REPO_ROOT=%~dp0.."
set "ASSETS_DIR=%REPO_ROOT%\project-demo\Assets"
set "SAMPLES_DIR=%ASSETS_DIR%\_Samples"

if not exist "%ASSETS_DIR%" (
  echo Could not find "%ASSETS_DIR%".
  exit /b 1
)

rem _Samples used to be one link, to the only package. rmdir without /s removes a junction, never what
rem it points to, and fails on a folder that has something in it.
fsutil reparsepoint query "%SAMPLES_DIR%" >nul 2>&1 && rmdir "%SAMPLES_DIR%"
if not exist "%SAMPLES_DIR%" mkdir "%SAMPLES_DIR%"

for /d %%P in ("%REPO_ROOT%\packages\*") do (
  if exist "%%P\Samples~" (
    set "LINK_PATH=%SAMPLES_DIR%\%%~nxP"
    if exist "!LINK_PATH!" rmdir "!LINK_PATH!"
    if exist "!LINK_PATH!" (
      echo "!LINK_PATH!" is in the way and is not a link.
      exit /b 1
    )
    mklink /J "!LINK_PATH!" "%%P\Samples~" >nul
    if errorlevel 1 (
      echo Failed to create the junction "!LINK_PATH!".
      exit /b 1
    )
    echo Linked project-demo\Assets\_Samples\%%~nxP -^> packages\%%~nxP\Samples~
  )
)
exit /b 0
