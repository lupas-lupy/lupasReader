@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem ============================================================
rem  downloadVoices.bat
rem  Descarga voces Piper de https://huggingface.co/rhasspy/piper-voices
rem  y las guarda en  voices\<idioma>\<voz>\
rem  Requiere Windows 10/11 (usa curl.exe incluido en el sistema).
rem ============================================================

set "BASE=https://huggingface.co/rhasspy/piper-voices/resolve/6992629d6fdfcf57cbf19cae34e747a532a390f6"
set "ESPEAK_URL=https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/espeak-ng-data.tar.bz2"
set "ESPEAK_SHA256=4135ccf82e1f40613491c0874d4945ae9e9c7840933d8e25a6f9e003d9ebf533"
set "OUT=%~dp0voices"
set "QUALITY=medium"
set "LANGS="
set "CUSTOM_VOICES="
set "FORCE=0"
set "DO_LIST=0"
set "DO_ESPEAK=0"
set "ALL_LANGS=es_ES es_MX es_AR en_US en_GB it_IT fr_FR pt_BR ca_ES"

if "%~1"=="" goto :usage

:parse
if "%~1"=="" goto :after_parse
set "A=%~1"
if /i "%A%"=="-h"      goto :usage
if /i "%A%"=="--help"  goto :usage
if /i "%A%"=="/?"      goto :usage
if /i "%A%"=="-list"    ( set "DO_LIST=1"   & shift & goto :parse )
if /i "%A%"=="-force"   ( set "FORCE=1"     & shift & goto :parse )
if /i "%A%"=="-espeak"  ( set "DO_ESPEAK=1" & shift & goto :parse )
if /i "%A%"=="-appdata" ( set "OUT=%APPDATA%\LupasReader\voices" & shift & goto :parse )
if /i "%A%"=="-all"     ( set "LANGS=!LANGS! %ALL_LANGS%" & shift & goto :parse )
if /i "%A%"=="-o" (
    if "%~2"=="" ( echo [ERROR] -o necesita una carpeta. & exit /b 1 )
    set "OUT=%~2"
    shift & shift & goto :parse
)
if /i "%A%"=="-q"       goto :parse_quality
if /i "%A%"=="-quality" goto :parse_quality
if /i "%A%"=="-voice" (
    if "%~2"=="" ( echo [ERROR] -voice necesita un valor, p.ej. es_ES-davefx-medium & exit /b 1 )
    set "CUSTOM_VOICES=!CUSTOM_VOICES! %~2"
    shift & shift & goto :parse
)
rem Cualquier otro argumento se interpreta como codigo de idioma
call :default_base %A%
if not defined BASE_ID (
    echo [ERROR] Idioma no reconocido: %A%
    echo         Usa -list para ver los idiomas, o -voice ^<voz^> para una voz concreta.
    exit /b 1
)
set "LANGS=!LANGS! %A%"
shift & goto :parse

:parse_quality
if "%~2"=="" ( echo [ERROR] %A% necesita un valor: x_low, low, medium o high & exit /b 1 )
set "QVAL=%~2"
set "QOK=0"
for %%Q in (x_low low medium high) do if /i "!QVAL!"=="%%Q" ( set "QUALITY=%%Q" & set "QOK=1" )
if "!QOK!"=="0" (
    echo [ERROR] Calidad no valida: %~2  ^(valores validos: x_low, low, medium, high^)
    exit /b 1
)
shift & shift & goto :parse

:after_parse
if "!DO_LIST!"=="1" goto :list

set "VOICES="
for %%L in (!LANGS!) do (
    call :default_base %%L
    set "VOICES=!VOICES! !BASE_ID!-!QUALITY!"
)
for %%V in (!CUSTOM_VOICES!) do set "VOICES=!VOICES! %%V"

if "!VOICES!"=="" if "!DO_ESPEAK!"=="0" ( echo [ERROR] No se ha indicado ninguna voz ni -espeak. & goto :usage )
where curl.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra curl.exe. Necesitas Windows 10 o superior. & exit /b 1 )

set "FAILED=0"
if "!DO_ESPEAK!"=="1" call :download_espeak
for %%V in (!VOICES!) do call :download %%V
echo.
if "!FAILED!"=="0" ( echo Terminado correctamente. Carpeta: %OUT% ) else ( echo Terminado con !FAILED! error^(es^). & exit /b 1 )
exit /b 0

rem ------------------------------------------------------------
rem  :download_espeak -> descarga y extrae espeak-ng-data en %OUT%
rem ------------------------------------------------------------
:download_espeak
where tar.exe >nul 2>nul
if errorlevel 1 (
    echo [ERROR] No se encuentra tar.exe para extraer espeak-ng-data. Necesitas Windows 10 ^(1803^) o superior.
    set /a FAILED+=1
    exit /b 1
)
set "ESPEAK_DIR=%OUT%\espeak-ng-data"
if "!FORCE!"=="0" if exist "%ESPEAK_DIR%\phontab" (
    echo [SALTADA] espeak-ng-data ya existe en !ESPEAK_DIR!
    exit /b 0
)
echo.
echo [DESCARGA] espeak-ng-data.tar.bz2
if not exist "%OUT%" mkdir "%OUT%"
set "ARCHIVE=%OUT%\espeak-ng-data.tar.bz2"
curl.exe -L --fail --retry 3 -# -o "!ARCHIVE!" "!ESPEAK_URL!"
if errorlevel 1 (
    echo [ERROR] Fallo al descargar espeak-ng-data.tar.bz2
    if exist "!ARCHIVE!" del "!ARCHIVE!" >nul 2>nul
    set /a FAILED+=1
    exit /b 1
)
set "ACTUAL_SHA="
for /f "skip=1 delims=" %%H in ('certutil -hashfile "!ARCHIVE!" SHA256 2^>nul') do (
    if not defined ACTUAL_SHA set "ACTUAL_SHA=%%H"
)
set "ACTUAL_SHA=!ACTUAL_SHA: =!"
if /i not "!ACTUAL_SHA!"=="!ESPEAK_SHA256!" (
    echo [ERROR] SHA-256 no coincide para espeak-ng-data.tar.bz2 ^(esperado !ESPEAK_SHA256!, obtenido !ACTUAL_SHA!^)
    if exist "!ARCHIVE!" del "!ARCHIVE!" >nul 2>nul
    set /a FAILED+=1
    exit /b 1
)
echo [EXTRAYENDO] en "%OUT%" ...
tar.exe -xf "!ARCHIVE!" -C "%OUT%"
set "TAR_ERR=%errorlevel%"
if exist "!ARCHIVE!" del "!ARCHIVE!" >nul 2>nul
if not "!TAR_ERR!"=="0" (
    echo [ERROR] Fallo al extraer espeak-ng-data.tar.bz2
    set /a FAILED+=1
    exit /b 1
)
if not exist "%ESPEAK_DIR%\phontab" (
    echo [ERROR] Se extrajo el archivo pero no se encontro "%ESPEAK_DIR%\phontab".
    set /a FAILED+=1
    exit /b 1
)
echo [OK] !ESPEAK_DIR!
exit /b 0

rem ------------------------------------------------------------
rem  :default_base <idioma>  ->  BASE_ID = <locale>-<voz>
rem  Edita esta tabla para cambiar las voces por defecto.
rem  Revisa la licencia de cada voz en su fichero MODEL_CARD.
rem ------------------------------------------------------------
:default_base
set "BASE_ID="
if /i "%~1"=="es_ES" set "BASE_ID=es_ES-davefx"
if /i "%~1"=="en_US" set "BASE_ID=en_US-ljspeech"
if /i "%~1"=="it_IT" set "BASE_ID=it_IT-paola"
if /i "%~1"=="fr_FR" set "BASE_ID=fr_FR-siwis"
if /i "%~1"=="pt_BR" set "BASE_ID=pt_BR-faber"
if /i "%~1"=="ca_ES" set "BASE_ID=ca_ES-upc_ona"
if /i "%~1"=="es_MX" set "BASE_ID=es_MX-ald"
if /i "%~1"=="es_AR" set "BASE_ID=es_AR-daniela"
if /i "%~1"=="en_GB" set "BASE_ID=en_GB-alba"
exit /b 0

rem ------------------------------------------------------------
rem  :download <locale-voz[-calidad]>   p.ej. es_ES-davefx-medium
rem ------------------------------------------------------------
:download
set "VID=%~1"
set "LC=" & set "VN=" & set "VQ="
for /f "tokens=1,2,3 delims=-" %%a in ("%VID%") do (
    set "LC=%%a"
    set "VN=%%b"
    set "VQ=%%c"
)
if "!LC!"=="" goto :badname
if "!VN!"=="" goto :badname
if "!VQ!"=="" (
    set "VQ=!QUALITY!"
    set "VID=!LC!-!VN!-!VQ!"
)
for /f "delims=_" %%f in ("!LC!") do set "FAM=%%f"

set "URL=%BASE%/!FAM!/!LC!/!VN!/!VQ!/%VID%"
set "DEST=%OUT%\!FAM!\%VID%"

if "!FORCE!"=="0" if exist "!DEST!\%VID%.onnx" if exist "!DEST!\%VID%.onnx.json" (
    echo [SALTADA] %VID% ya existe en !DEST!
    exit /b 0
)

echo.
echo [DESCARGA] %VID%
if not exist "!DEST!" mkdir "!DEST!"

curl.exe -L --fail --retry 3 -# -o "!DEST!\%VID%.onnx" "!URL!.onnx"
if errorlevel 1 goto :fail
curl.exe -L --fail --retry 3 -sS -o "!DEST!\%VID%.onnx.json" "!URL!.onnx.json"
if errorlevel 1 goto :fail

rem MODEL_CARD con la licencia/dataset de la voz (opcional)
curl.exe -L --fail -sS -o "!DEST!\MODEL_CARD" "%BASE%/!FAM!/!LC!/!VN!/!VQ!/MODEL_CARD" >nul 2>nul
if errorlevel 1 if exist "!DEST!\MODEL_CARD" del "!DEST!\MODEL_CARD" >nul 2>nul

echo [OK] !DEST!
exit /b 0

:badname
echo [ERROR] Nombre de voz no valido: %VID%  (formato: es_ES-davefx-medium)
set /a FAILED+=1
exit /b 1

:fail
echo [ERROR] Fallo al descargar %VID%  ^(puede que no exista en calidad !VQ! o sin conexion^)
rem Limpia ficheros incompletos
del "!DEST!\%VID%.onnx" >nul 2>nul
del "!DEST!\%VID%.onnx.json" >nul 2>nul
rmdir "!DEST!" >nul 2>nul
set /a FAILED+=1
exit /b 1

:list
echo Voces por defecto ^(calidad: !QUALITY!^):
for %%L in (%ALL_LANGS%) do (
    call :default_base %%L
    echo   %%L  -^>  !BASE_ID!-!QUALITY!
)
echo.
echo Otras voces disponibles ^(usar con -voice ^<nombre^> [-q ^<calidad^>]^):
echo   es_ES : es_ES-sharvard
echo   en_US : en_US-amy, en_US-bryce, en_US-danny, en_US-joe, en_US-john,
echo           en_US-kathleen, en_US-kristin, en_US-kusal, en_US-lessac,
echo           en_US-mike, en_US-ryan, en_US-sam
echo   en_GB : en_GB-alan, en_GB-cori, en_GB-semaine,
echo           en_GB-northern_english_male, en_GB-northern_english_female
echo   it_IT : it_IT-riccardo, it_IT-serena
echo   fr_FR : fr_FR-gilles, fr_FR-tom
echo   ca_ES : ca_ES-upc_pau
echo.
echo Calidades posibles: x_low, low, medium ^(por defecto^), high
echo Nota: no todas las voces tienen todos los niveles de calidad.
echo Catalogo completo: https://huggingface.co/rhasspy/piper-voices/tree/main
exit /b 0

:usage
echo.
echo Uso: downloadVoices.bat [idiomas^|-all] [opciones]
echo.
echo   es_ES en_US it_IT fr_FR pt_BR ca_ES es_MX es_AR en_GB
echo                         Descarga la voz por defecto de cada codigo indicado
echo   -all                  Una voz por defecto de cada codigo anterior
echo   -espeak               Descarga y extrae espeak-ng-data en voices\espeak-ng-data\
echo   -q ^<calidad^>          Calidad: x_low, low, medium ^(por defecto^) o high
echo   -voice ^<voz^>          Voz concreta, p.ej. es_MX-claude-high o es_ES-sharvard
echo   -appdata              Guarda en %%APPDATA%%\LupasReader\voices\
echo   -o ^<carpeta^>          Carpeta de destino ^(por defecto: .\voices^)
echo   -force                Vuelve a descargar aunque ya exista
echo   -list                 Muestra las voces por defecto y otras disponibles
echo   -h                    Muestra esta ayuda
echo.
echo Destino: voices\^<idioma^>\^<voz^>\   ^(.onnx, .onnx.json y MODEL_CARD^)
echo.
echo Ejemplos:
echo   downloadVoices.bat es_ES                         ^(por defecto: medium^)
echo   downloadVoices.bat es_ES -q x_low                ^(calidad x_low^)
echo   downloadVoices.bat es_ES -q low                  ^(calidad low^)
echo   downloadVoices.bat es_ES -q medium               ^(calidad medium^)
echo   downloadVoices.bat es_ES -q high                 ^(calidad high^)
echo   downloadVoices.bat -all -q low
echo   downloadVoices.bat -espeak
echo   downloadVoices.bat es_ES -espeak
echo   downloadVoices.bat -voice es_ES-sharvard-medium
echo.
echo Catalogo completo ^(navegador^): https://huggingface.co/rhasspy/piper-voices/tree/main
echo AVISO: cada voz tiene su propia licencia ^(ver MODEL_CARD^) antes de redistribuirla.
exit /b 0
