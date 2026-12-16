@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem ============================================================
rem  downloadTranslationModels.bat
rem  Descarga modelos ONNX Int8 de traduccion neuronal
rem  (Opus-MT por pares y NLLB-200 multilingue) en  translations\
rem  Requiere Windows 10/11 (usa curl.exe incluido en el sistema).
rem ============================================================

set "OUT=%~dp0translations"
set "MODELS="
set "FORCE=0"
set "DO_LIST=0"
set "DEFAULT_MODELS=es-en en-es"
set "ALL_OPUS_MODELS=en-es es-en fr-es it-es es-it en-fr fr-en it-en en-it en-de de-en es-de"
set "VALID_MODELS=%ALL_OPUS_MODELS% nllb-200"

if "%~1"=="" (
    set "MODELS=%DEFAULT_MODELS%"
    goto :after_parse
)

:parse
if "%~1"=="" goto :after_parse
set "A=%~1"
if /i "%A%"=="-h"       goto :usage
if /i "%A%"=="--help"   goto :usage
if /i "%A%"=="/?"       goto :usage
if /i "%A%"=="-list"    ( set "DO_LIST=1" & shift & goto :parse )
if /i "%A%"=="-force"   ( set "FORCE=1"   & shift & goto :parse )
if /i "%A%"=="-appdata" ( set "OUT=%APPDATA%\LupasReader\translations" & shift & goto :parse )
if /i "%A%"=="-o" (
    if "%~2"=="" ( echo [ERROR] -o necesita una carpeta. & exit /b 1 )
    set "OUT=%~2"
    shift & shift & goto :parse
)
if /i "%A%"=="-default" (
    set "MODELS=!MODELS! %DEFAULT_MODELS%"
    shift & goto :parse
)
if /i "%A%"=="-all" (
    set "MODELS=!MODELS! %ALL_OPUS_MODELS%"
    shift & goto :parse
)
set "VALID=0"
for %%M in (%VALID_MODELS%) do if /i "%A%"=="%%M" (
    set "MODELS=!MODELS! %%M"
    set "VALID=1"
)
if "!VALID!"=="0" (
    echo [ERROR] Modelo no reconocido: %A%
    echo         Usa -list para ver los modelos disponibles.
    exit /b 1
)
shift & goto :parse

:after_parse
if "!DO_LIST!"=="1" goto :list
if "!MODELS!"=="" set "MODELS=%DEFAULT_MODELS%"

where curl.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra curl.exe. Necesitas Windows 10 o superior. & exit /b 1 )

if not exist "%OUT%" mkdir "%OUT%"

set "FAILED=0"
for %%M in (!MODELS!) do call :download_one %%M
echo.
if "!FAILED!"=="0" ( echo Terminado correctamente. Carpeta: %OUT% ) else ( echo Terminado con !FAILED! error^(es^). & exit /b 1 )
exit /b 0

:download_one
set "MID=%~1"
if /i "%MID%"=="nllb-200" (
    set "MODEL_DIR=%OUT%\nllb-200-distilled-600M"
    set "BASE_URL=https://huggingface.co/Xenova/nllb-200-distilled-600M/resolve/main"
    if not exist "!MODEL_DIR!" mkdir "!MODEL_DIR!"
    call :fetch "!MODEL_DIR!\encoder_model_quantized.onnx"        "!BASE_URL!/onnx/encoder_model_quantized.onnx"        0
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\decoder_model_merged_quantized.onnx" "!BASE_URL!/onnx/decoder_model_merged_quantized.onnx" 0
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\tokenizer.json"                      "!BASE_URL!/tokenizer.json"                      0
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\sentencepiece.bpe.model"             "!BASE_URL!/sentencepiece.bpe.model"             0
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\config.json"                         "!BASE_URL!/config.json"                         0
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\generation_config.json"              "!BASE_URL!/generation_config.json"              1
    exit /b 0
)

set "MODEL_DIR=%OUT%\opus-mt-%MID%"
set "BASE_URL=https://huggingface.co/Xenova/opus-mt-%MID%/resolve/main"
if not exist "!MODEL_DIR!" mkdir "!MODEL_DIR!"
call :fetch "!MODEL_DIR!\encoder_model_quantized.onnx"        "!BASE_URL!/onnx/encoder_model_quantized.onnx"        0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\decoder_model_merged_quantized.onnx" "!BASE_URL!/onnx/decoder_model_merged_quantized.onnx" 0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\source.spm"                          "!BASE_URL!/source.spm"                          0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\target.spm"                          "!BASE_URL!/target.spm"                          0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\vocab.json"                          "!BASE_URL!/vocab.json"                          0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\config.json"                         "!BASE_URL!/config.json"                         0
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\generation_config.json"              "!BASE_URL!/generation_config.json"              1
exit /b 0

:fetch
set "DEST=%~1"
set "FURL=%~2"
set "IS_OPT=%~3"
for %%F in ("%DEST%") do set "FNAME=%%~nxF"
if "!FORCE!"=="0" if exist "%DEST%" (
    echo [SALTADA] !FNAME! ya existe en "%DEST%"
    exit /b 0
)
echo.
echo [DESCARGA] !FNAME! ^<- %FURL%
curl.exe -L --fail --retry 3 -# -o "%DEST%.tmp" "%FURL%"
if errorlevel 1 (
    if exist "%DEST%.tmp" del "%DEST%.tmp" >nul 2>nul
    if "!IS_OPT!"=="1" (
        echo [AVISO] Archivo opcional no disponible: !FNAME!
        exit /b 0
    )
    echo [ERROR] Fallo al descargar !FNAME!
    set /a FAILED+=1
    exit /b 1
)
move /y "%DEST%.tmp" "%DEST%" >nul
echo [OK] %DEST%
exit /b 0

:list
echo Modelos ONNX Int8 de traduccion disponibles:
echo   Opus-MT ^(pares directos, ~80-120 MB cada uno^):
echo     es-en     Espanol -^> Ingles   ^(por defecto^)
echo     en-es     Ingles -^> Espanol   ^(por defecto^)
echo     fr-es     Frances -^> Espanol
echo     it-es     Italiano -^> Espanol
echo     es-it     Espanol -^> Italiano
echo     en-fr     Ingles -^> Frances
echo     fr-en     Frances -^> Ingles
echo     it-en     Italiano -^> Ingles
echo     en-it     Ingles -^> Italiano
echo     en-de     Ingles -^> Aleman
echo     de-en     Aleman -^> Ingles
echo     es-de     Espanol -^> Aleman
echo.
echo   Multilingue ^(Opcion B, ~700 MB Int8, ~200 idiomas^):
echo     nllb-200  NLLB-200 Distilled 600M ^(Xenova/nllb-200-distilled-600M^)
exit /b 0

:usage
echo Uso: %~nx0 [modelos...] [opciones]
echo.
echo Sin argumentos descarga los modelos por defecto: %DEFAULT_MODELS%
echo.
echo Opciones:
echo   -default   Anade los modelos por defecto ^(es-en en-es^)
echo   -all       Descarga todos los pares Opus-MT ^(sin nllb-200^)
echo   -list      Muestra los modelos disponibles
echo   -force     Sobrescribe modelos existentes
echo   -appdata   Guarda en %%APPDATA%%\LupasReader\translations
echo   -o ^<dir^>   Carpeta de destino ^(por defecto: .\translations^)
echo   -h, --help Muestra esta ayuda
echo.
echo Ejemplos:
echo   %~nx0
echo   %~nx0 en-es es-en fr-es it-es
echo   %~nx0 nllb-200
echo   %~nx0 -default nllb-200 -appdata
exit /b 0
