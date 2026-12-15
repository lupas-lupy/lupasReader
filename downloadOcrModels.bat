@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem ============================================================
rem  downloadOcrModels.bat
rem  Descarga modelos ONNX de OCR neuronal (PP-OCRv4/v3 / RapidOCR)
rem  y sus diccionarios de caracteres en  ocr\
rem  Requiere Windows 10/11 (usa curl.exe incluido en el sistema).
rem ============================================================

set "OUT=%~dp0ocr"
set "MODELS="
set "FORCE=0"
set "DO_LIST=0"
set "DEFAULT_MODELS=det en es"
set "ALL_MODELS=det en es multi"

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
if /i "%A%"=="-appdata" ( set "OUT=%APPDATA%\LupasReader\ocr" & shift & goto :parse )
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
    set "MODELS=!MODELS! %ALL_MODELS%"
    shift & goto :parse
)
set "VALID=0"
for %%M in (det en es multi) do if /i "%A%"=="%%M" (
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
if /i "%MID%"=="det" (
    call :fetch "ch_PP-OCRv4_det_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv4/ch_PP-OCRv4_det_infer.onnx"
    exit /b !errorlevel!
)
if /i "%MID%"=="en" (
    call :fetch "en_PP-OCRv3_rec_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv3/en_PP-OCRv3_rec_infer.onnx"
    if errorlevel 1 exit /b 1
    call :fetch "en_PP-OCRv3_rec_infer.txt" "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/main/ppocr/utils/en_dict.txt"
    exit /b !errorlevel!
)
if /i "%MID%"=="es" (
    call :fetch "spanish_rec_v19.onnx" "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/main/spanish_rec_v19.onnx"
    if errorlevel 1 exit /b 1
    call :fetch "spanish_rec_v19.txt" "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/main/ppocr_keys_es.txt"
    exit /b !errorlevel!
)
if /i "%MID%"=="multi" (
    call :fetch "ch_PP-OCRv4_rec_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/main/PP-OCRv4/ch_PP-OCRv4_rec_infer.onnx"
    if errorlevel 1 exit /b 1
    call :fetch "ch_PP-OCRv4_rec_infer.txt" "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/main/ppocr/utils/ppocr_keys_v1.txt"
    exit /b !errorlevel!
)
exit /b 1

:fetch
set "FNAME=%~1"
set "FURL=%~2"
set "DEST=%OUT%\%FNAME%"
if "!FORCE!"=="0" if exist "%DEST%" (
    echo [SALTADA] %FNAME% ya existe en "%OUT%"
    exit /b 0
)
echo.
echo [DESCARGA] %FNAME%
curl.exe -L --fail --retry 3 -# -o "%DEST%.tmp" "%FURL%"
if errorlevel 1 (
    echo [ERROR] Fallo al descargar %FNAME%
    if exist "%DEST%.tmp" del "%DEST%.tmp" >nul 2>nul
    set /a FAILED+=1
    exit /b 1
)
move /y "%DEST%.tmp" "%DEST%" >nul
echo [OK] %DEST%
exit /b 0

:list
echo Modelos OCR ONNX disponibles:
echo   det    Detector de texto PP-OCRv4 (obligatorio)
echo          ch_PP-OCRv4_det_infer.onnx
echo   en     Reconocimiento Ingles PP-OCRv3 + diccionario
echo          en_PP-OCRv3_rec_infer.onnx + en_PP-OCRv3_rec_infer.txt
echo   es     Reconocimiento Espanol (rapidocr-spanish) + diccionario
echo          spanish_rec_v19.onnx + spanish_rec_v19.txt
echo   multi  Reconocimiento Multilingue CJK/EN PP-OCRv4 + diccionario
echo          ch_PP-OCRv4_rec_infer.onnx + ch_PP-OCRv4_rec_infer.txt
echo.
echo Repositorios:
echo   https://huggingface.co/SWHL/RapidOCR
echo   https://huggingface.co/alfonsodlg/rapidocr-spanish
exit /b 0

:usage
echo.
echo Uso: downloadOcrModels.bat [modelos^|-default^|-all] [opciones]
echo.
echo   ^(sin opciones^)   Descarga det + en + es en .\ocr\
echo   -default         Descarga det + en + es
echo   -all             Descarga det + en + es + multi
echo   det en es multi  Descarga modelos concretos
echo   -appdata         Guarda en %%APPDATA%%\LupasReader\ocr\
echo   -o ^<carpeta^>     Carpeta de destino ^(por defecto: .\ocr^)
echo   -force           Vuelve a descargar aunque ya existan
echo   -list            Muestra los modelos disponibles y URLs
echo   -h               Muestra esta ayuda
echo.
exit /b 0
