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
set "DEFAULT_MODELS=det-v5 latin-v5 es"
set "ALL_MODELS=det-v5 det-server det latin-v5 en-v5 es en multi"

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
for %%M in (%ALL_MODELS%) do if /i "%A%"=="%%M" (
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
if /i "%MID%"=="det-v5" (
    call :fetch "PP-OCRv5_mobile_det_infer.onnx" "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/detection/v5/det.onnx" "61824840edf6e74581898930b8091b1b2318f4b2705a2e8a40ad3de7ac480133"
    exit /b !errorlevel!
)
if /i "%MID%"=="det-server" (
    call :fetch "ch_PP-OCRv4_det_server_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_det_server_infer.onnx" "cfa39a3f298f6d3fc71789834d15da36d11a6c59b489fc16ea4733728012f786"
    exit /b !errorlevel!
)
if /i "%MID%"=="det" (
    call :fetch "ch_PP-OCRv4_det_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_det_infer.onnx" "d2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9"
    exit /b !errorlevel!
)
if /i "%MID%"=="latin-v5" (
    call :fetch "latin_PP-OCRv5_rec_mobile_infer.onnx" "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/latin/rec.onnx" "614ffc2d6d3902d360fad7f1b0dd455ee45e877069d14c4e51a99dc4ef144409"
    if errorlevel 1 exit /b 1
    call :fetch "latin_PP-OCRv5_rec_mobile_infer.txt" "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/latin/dict.txt" "3c0a8a79b612653c25f765271714f71281e4e955962c153e272b7b8c1d2b13ff"
    exit /b !errorlevel!
)
if /i "%MID%"=="en-v5" (
    call :fetch "en_PP-OCRv5_rec_mobile_infer.onnx" "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/english/rec.onnx" "4e16deb22c4da6468bdca539b2cd3c8687825538b67109177c47d359ab994cd7"
    if errorlevel 1 exit /b 1
    call :fetch "en_PP-OCRv5_rec_mobile_infer.txt" "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/languages/english/dict.txt" "e025a66d31f327ba0c232e03f407ae8d105e1e709e7ccb3f408aa778c24e70d6"
    exit /b !errorlevel!
)
if /i "%MID%"=="en" (
    call :fetch "en_PP-OCRv3_rec_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv3/en_PP-OCRv3_rec_infer.onnx" "ef7abd8bd3629ae57ea2c28b425c1bd258a871b93fd2fe7c433946ade9b5d9ea"
    if errorlevel 1 exit /b 1
    call :fetch "en_PP-OCRv3_rec_infer.txt" "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/5cf92330404ea5860077b488557bdce2268e980e/ppocr/utils/en_dict.txt" "5662df9d2d03f0e8ca0d3b0649d6acbab904b6a14b3d3521463c71c37c668ce3"
    exit /b !errorlevel!
)
if /i "%MID%"=="es" (
    call :fetch "spanish_rec_v19.onnx" "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/a49dbea6a54ccecc0d67c8e5d4358c54f295a3df/spanish_rec_v19.onnx" "861d912c0ded7fb119bdbad8ad8d23fdffed65aca2b928d6734cb8f2b704d6af"
    if errorlevel 1 exit /b 1
    call :fetch "spanish_rec_v19.txt" "https://huggingface.co/alfonsodlg/rapidocr-spanish/resolve/a49dbea6a54ccecc0d67c8e5d4358c54f295a3df/ppocr_keys_es.txt" "2b1aff015bf7f021baef0f41f3cc7b7e8441bce0bbe5c773f8aae24866177704"
    exit /b !errorlevel!
)
if /i "%MID%"=="multi" (
    call :fetch "ch_PP-OCRv4_rec_infer.onnx" "https://huggingface.co/SWHL/RapidOCR/resolve/1cfba2e90fc938db55889873735088de210cc173/PP-OCRv4/ch_PP-OCRv4_rec_infer.onnx" "48fc40f24f6d2a207a2b1091d3437eb3cc3eb6b676dc3ef9c37384005483683b"
    if errorlevel 1 exit /b 1
    call :fetch "ch_PP-OCRv4_rec_infer.txt" "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/5cf92330404ea5860077b488557bdce2268e980e/ppocr/utils/ppocr_keys_v1.txt" "a1c84d9bdb9ab29043c58896224d32941783eb821629618416dcb08f12886492"
    exit /b !errorlevel!
)
exit /b 1

:fetch
set "FNAME=%~1"
set "FURL=%~2"
set "EXPECTED_SHA=%~3"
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
if not "!EXPECTED_SHA!"=="" (
    call :verify_sha256 "%DEST%.tmp" "!EXPECTED_SHA!" "%FNAME%"
    if errorlevel 1 (
        if exist "%DEST%.tmp" del "%DEST%.tmp" >nul 2>nul
        set /a FAILED+=1
        exit /b 1
    )
)
move /y "%DEST%.tmp" "%DEST%" >nul
echo [OK] %DEST%
exit /b 0

:verify_sha256
set "VFILE=%~1"
set "VEXP=%~2"
set "VNAME=%~3"
set "ACTUAL_SHA="
for /f "skip=1 delims=" %%H in ('certutil -hashfile "%VFILE%" SHA256 2^>nul') do (
    if not defined ACTUAL_SHA set "ACTUAL_SHA=%%H"
)
set "ACTUAL_SHA=!ACTUAL_SHA: =!"
if /i not "!ACTUAL_SHA!"=="!VEXP!" (
    echo [ERROR] SHA-256 no coincide para !VNAME! ^(esperado !VEXP!, obtenido !ACTUAL_SHA!^)
    exit /b 1
)
exit /b 0

:list
echo Modelos OCR ONNX disponibles:
echo   det-v5     Detector PP-OCRv5 Mobile (~5 MB) - Recomendado: mejor deteccion en bocadillos
echo   det-server Detector PP-OCRv4 Server (~110 MB) - Maxima precision en fondos complejos (mas lento)
echo   det        Detector PP-OCRv4 Mobile (~5 MB) - Clasico ligero y muy rapido en CPU
echo   latin-v5   Latin/Europeo PP-OCRv5 (~12 MB) - Recomendado: ES/EN/FR/IT/PT/CA/DE con acentos
echo   en-v5      Ingles PP-OCRv5 (~12 MB) - Especializado en ingles; mejora notable sobre v3
echo   es         Espanol v19 (~11 MB) - Afinado especificamente para espanol
echo   en         Ingles PP-OCRv3 (~10 MB) - Clasico ligero solo para ingles
echo   multi      Multilingue CJK/EN PP-OCRv4 (~11 MB) - Chino, japones e ingles (manga)
echo.
echo Repositorios:
echo   https://huggingface.co/monkt/paddleocr-onnx
echo   https://huggingface.co/SWHL/RapidOCR
echo   https://huggingface.co/alfonsodlg/rapidocr-spanish
exit /b 0

:usage
echo.
echo Uso: downloadOcrModels.bat [modelos^|-default^|-all] [opciones]
echo.
echo   ^(sin opciones^)   Descarga det-v5 + latin-v5 + es en .\ocr\
echo   -default         Descarga det-v5 + latin-v5 + es
echo   -all             Descarga todos los modelos disponibles
echo   ^<modelos...^>     Descarga modelos concretos ^(usa -list para ver IDs^)
echo   -appdata         Guarda en %%APPDATA%%\LupasReader\ocr\
echo   -o ^<carpeta^>     Carpeta de destino ^(por defecto: .\ocr^)
echo   -force           Vuelve a descargar aunque ya existan
echo   -list            Muestra los modelos disponibles y descripciones
echo   -h               Muestra esta ayuda
echo.
exit /b 0
