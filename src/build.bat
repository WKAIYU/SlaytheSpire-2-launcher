@echo off
chcp 65001 >nul
setlocal

rem All paths are derived from this script's location, so no non-ASCII
rem literals are needed even when the project lives under a Chinese folder.
set "SRC=%~dp0"
rem Auto-detect the game dir (contains SlayTheSpire2.exe) instead of hardcoding
rem a folder name or a relative level. Works both before and after the source
rem folder is moved into _开发资料 and the game folder is renamed.
set "GAME="
if defined STS2_GAME_DIR if exist "%STS2_GAME_DIR%\SlayTheSpire2.exe" set "GAME=%STS2_GAME_DIR%"
if not defined GAME for /d %%D in ("%~dp0..\..\*") do if exist "%%D\SlayTheSpire2.exe" if not defined GAME set "GAME=%%~fD"
if not defined GAME for /d %%D in ("%~dp0..\*") do if exist "%%D\SlayTheSpire2.exe" if not defined GAME set "GAME=%%~fD"
if not defined GAME ( echo [FAIL] Game dir with SlayTheSpire2.exe not found. & exit /b 1 )
echo [INFO] GAME=%GAME%

rem Build mode (1.3.0): framework = default ~0.4 MB, needs .NET 10 desktop runtime;
rem selfcontained / sc = ~80-150 MB stand-alone exe, works on a fresh PC.
rem Each mode publishes into its OWN folder so the two builds never overwrite
rem each other; self-contained also never overwrites the game root exe.
set "MODE=%~1"
if not defined MODE set "MODE=framework"
set "SC=0"
set "OUT=%TEMP%\sts2launcher_publish"
if /i "%MODE%"=="framework" goto :mode_ok
if /i "%MODE%"=="selfcontained" goto :mode_sc
if /i "%MODE%"=="sc" goto :mode_sc
echo [FAIL] Unknown mode "%MODE%". Use: build.bat framework ^| selfcontained
exit /b 1
:mode_sc
set "SC=1"
set "OUT=%TEMP%\sts2launcher_publish_sc"
:mode_ok
echo [INFO] MODE=%MODE%
echo [INFO] OUT=%OUT%

echo [1/3] Publishing Sts2Launcher ...
if "%SC%"=="1" goto :publish_sc
dotnet publish "%SRC%Sts2Launcher.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "%OUT%"
if errorlevel 1 goto :fail
goto :published
:publish_sc
dotnet publish "%SRC%Sts2Launcher.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "%OUT%"
if errorlevel 1 goto :fail
:published

echo [2/3] Copying deliverables ...
if "%SC%"=="1" goto :copy_sc
if not exist "%GAME%\launcher_tools" mkdir "%GAME%\launcher_tools"
copy /Y "%OUT%\Sts2Launcher.exe" "%GAME%\Sts2Launcher.exe" >nul
rem Check the launcher copy on its own: a running launcher locks the exe, and a
rem later successful copy would otherwise reset ERRORLEVEL and hide the failure.
if errorlevel 1 (
  echo [FAIL] Could not overwrite Sts2Launcher.exe - close the running launcher first.
  exit /b 1
)
copy /Y "%SRC%vendor\7z.exe" "%GAME%\launcher_tools\7z.exe" >nul
copy /Y "%SRC%vendor\7z.dll" "%GAME%\launcher_tools\7z.dll" >nul
copy /Y "%SRC%vendor\LICENSE_7zip.txt" "%GAME%\launcher_tools\LICENSE_7zip.txt" >nul
copy /Y "%SRC%vendor\License.txt" "%GAME%\launcher_tools\License.txt" >nul
if errorlevel 1 goto :fail
echo [3/3] Done.
echo Launcher: %GAME%\Sts2Launcher.exe
goto :notes

:copy_sc
rem Stand-alone build stays in its own folder: the game root exe is untouched.
if not exist "%GAME%\launcher_tools\self_contained" mkdir "%GAME%\launcher_tools\self_contained"
copy /Y "%OUT%\Sts2Launcher.exe" "%GAME%\launcher_tools\self_contained\Sts2Launcher.exe" >nul
if errorlevel 1 goto :fail
echo [3/3] Done.
echo Self-contained launcher: %GAME%\launcher_tools\self_contained\Sts2Launcher.exe
echo (Game root Sts2Launcher.exe was NOT overwritten.)

:notes
echo.
echo Modes:
echo   build.bat framework       framework-dependent single file ^(~0.4 MB, default^)
echo   build.bat selfcontained   stand-alone single file ^(~80-150 MB, no .NET needed^)
echo.
echo Publish output for this run: %OUT%
goto :eof

:fail
echo Build FAILED.
exit /b 1
