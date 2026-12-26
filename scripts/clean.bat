@echo off
REM DownloadMaster - remove build output (bin, obj), test-output and the app builds in ship.
REM Kept: the tools in src\DownloadMaster\tools, ship\extension (a browser may load the extension from there) and
REM ship\chrome-web-store (store pictures).
REM   clean.bat --yes   skip the question
setlocal EnableDelayedExpansion
for %%I in ("%~dp0..") do set "ROOT=%%~fI"
cd /d "%ROOT%"

echo This deletes the bin\ and obj\ folders, test-output\ and the app builds in ship\ in %ROOT%
if /I not "%~1"=="--yes" (
    set /p CONFIRM=Continue? [Y/N]:
    if /I not "!CONFIRM!"=="Y" exit /b 0
)

for %%P in (src\DownloadMaster src\DownloadMaster.Cli tests\ImageConversion.Regression tests\DownloadEngine.Regression tests\Cli.Regression) do (
    if exist "%ROOT%\%%P\bin" rmdir /s /q "%ROOT%\%%P\bin"
    if exist "%ROOT%\%%P\obj" rmdir /s /q "%ROOT%\%%P\obj"
)
if exist "%ROOT%\test-output" rmdir /s /q "%ROOT%\test-output"
for /d %%D in ("%ROOT%\ship\*") do (
    if /I not "%%~nxD"=="extension" if /I not "%%~nxD"=="chrome-web-store" rmdir /s /q "%%D"
)
echo Clean.
exit /b 0
