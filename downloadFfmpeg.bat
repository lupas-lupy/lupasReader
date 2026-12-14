@echo off
setlocal EnableExtensions
rem ============================================================
rem  downloadFfmpeg.bat
rem  Descarga ffmpeg.exe (build estatico oficial para Windows x64)
rem  y lo guarda en  src\LupasReader\Assets\Tools\ffmpeg.exe
rem  para que quede embebido al compilar LupasReader.
rem  Requiere Windows 10/11 (usa curl.exe y tar.exe del sistema).
rem ============================================================

set "URL=https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
set "DEST=%~dp0src\LupasReader\Assets\Tools"
set "TARGET=%DEST%\ffmpeg.exe"
set "FORCE=0"

if /i "%~1"=="-h"     goto :usage
if /i "%~1"=="--help" goto :usage
if /i "%~1"=="/?"     goto :usage
if /i "%~1"=="-force" set "FORCE=1"

if "%FORCE%"=="0" if exist "%TARGET%" (
    echo [SALTADA] ffmpeg.exe ya existe en "%TARGET%". Usa -force para reemplazarlo.
    exit /b 0
)

where curl.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra curl.exe. Necesitas Windows 10 o superior. & exit /b 1 )
where tar.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra tar.exe. Necesitas Windows 10 ^(1803^) o superior. & exit /b 1 )

if not exist "%DEST%" mkdir "%DEST%"
set "ZIP=%DEST%\ffmpeg-release-essentials.zip"
set "TMP=%DEST%\_ffmpeg_tmp"
if exist "%TMP%" rmdir /s /q "%TMP%" >nul 2>nul

echo [DESCARGA] %URL%
curl.exe -L --fail --retry 3 -# -o "%ZIP%" "%URL%"
if errorlevel 1 (
    echo [ERROR] Fallo al descargar FFmpeg.
    if exist "%ZIP%" del "%ZIP%" >nul 2>nul
    exit /b 1
)

echo [EXTRAYENDO] ffmpeg.exe ...
mkdir "%TMP%"
tar.exe -xf "%ZIP%" -C "%TMP%"
set "TAR_ERR=%errorlevel%"
if exist "%ZIP%" del "%ZIP%" >nul 2>nul
if not "%TAR_ERR%"=="0" (
    echo [ERROR] Fallo al extraer el archivo ZIP.
    rmdir /s /q "%TMP%" >nul 2>nul
    exit /b 1
)

for /r "%TMP%" %%F in (ffmpeg.exe) do (
    if exist "%%F" (
        move /y "%%F" "%TARGET%" >nul
        goto :found
    )
)

echo [ERROR] No se encontro ffmpeg.exe dentro del ZIP descargado.
rmdir /s /q "%TMP%" >nul 2>nul
exit /b 1

:found
rmdir /s /q "%TMP%" >nul 2>nul
if not exist "%TARGET%" (
    echo [ERROR] No se pudo copiar ffmpeg.exe a "%TARGET%".
    exit /b 1
)

echo [OK] Instalado en "%TARGET%"
exit /b 0

:usage
echo.
echo Uso: downloadFfmpeg.bat [-force]
echo.
echo   ^(sin opciones^)   Descarga ffmpeg.exe en src\LupasReader\Assets\Tools\
echo   -force           Vuelve a descargar y sobreescribir si ya existe
echo   -h               Muestra esta ayuda
echo.
exit /b 0
