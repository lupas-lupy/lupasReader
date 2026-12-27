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
    set "BASE_URL=https://huggingface.co/Xenova/nllb-200-distilled-600M/resolve/261c31d1a5732c67cdd16d80e8d6088507c7ccea"
    if not exist "!MODEL_DIR!" mkdir "!MODEL_DIR!"
    call :fetch "!MODEL_DIR!\encoder_model_quantized.onnx"        "!BASE_URL!/onnx/encoder_model_quantized.onnx"        0 "5cde664eacba07a62f198857ec6c06e09572b1ebb77c8137f1fa99ac604a3a28"
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\decoder_model_merged_quantized.onnx" "!BASE_URL!/onnx/decoder_model_merged_quantized.onnx" 0 "dd66608c2a4194e78f95548fa0e64f24302303698c5b09fa8e1f9e16ec00676b"
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\tokenizer.json"                      "!BASE_URL!/tokenizer.json"                      0 "8ac789ad7dabea44d41537822d48c516ba358374c51813e2cba78c006e150c94"
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\sentencepiece.bpe.model"             "!BASE_URL!/sentencepiece.bpe.model"             0 "14bb8dfb35c0ffdea7bc01e56cea38b9e3d5efcdcb9c251d6b40538e1aab555a"
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\config.json"                         "!BASE_URL!/config.json"                         0 "52f035acb54ac80e5ef7fe78d6967f8ddf8e8799f078d1a92a2c8168d8ff4a20"
    if errorlevel 1 exit /b 1
    call :fetch "!MODEL_DIR!\generation_config.json"              "!BASE_URL!/generation_config.json"              1 "1ce846259ae04c572ae1863e358534bbc376ff3d3f100b1494feda6200b51de8"
    exit /b 0
)

call :resolve_opus_commit "!MID!"
set "MODEL_DIR=%OUT%\opus-mt-%MID%"
set "BASE_URL=https://huggingface.co/Xenova/opus-mt-%MID%/resolve/!REPO_SHA!"
if not exist "!MODEL_DIR!" mkdir "!MODEL_DIR!"
call :fetch "!MODEL_DIR!\encoder_model_quantized.onnx"        "!BASE_URL!/onnx/encoder_model_quantized.onnx"        0 "!SHA_ENC!"
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\decoder_model_merged_quantized.onnx" "!BASE_URL!/onnx/decoder_model_merged_quantized.onnx" 0 "!SHA_DEC!"
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\source.spm"                          "!BASE_URL!/source.spm"                          0 "!SHA_SPM!"
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\target.spm"                          "!BASE_URL!/target.spm"                          0 ""
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\vocab.json"                          "!BASE_URL!/vocab.json"                          0 "!SHA_VOC!"
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\config.json"                         "!BASE_URL!/config.json"                         0 "!SHA_CFG!"
if errorlevel 1 exit /b 1
call :fetch "!MODEL_DIR!\generation_config.json"              "!BASE_URL!/generation_config.json"              1 "!SHA_GEN!"
exit /b 0

:resolve_opus_commit
set "REPO_SHA=main" & set "SHA_ENC=" & set "SHA_DEC=" & set "SHA_SPM=" & set "SHA_VOC=" & set "SHA_CFG=" & set "SHA_GEN="
if /i "%~1"=="es-en" ( set "REPO_SHA=eadfd7c658a9d8929ac3b8e996b68a68e2c7d480" & set "SHA_ENC=c01e70f8455efc350831aa2af7ed187b16829241f0018ba07d1ba643a391bc18" & set "SHA_DEC=4cd91ab30240d295ce907b5100826031838c672005e57e524d711122d75605fa" & set "SHA_SPM=e236ee6d866b635c0142114f8647f39831f9d92534aa2aad75c942f6a78ad0e3" & set "SHA_VOC=b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163" & set "SHA_CFG=fab3a7f93185bc5aa7b419f6a1e6e74d98c8f2a506c94493d3019bf46da3478d" & set "SHA_GEN=b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803" )
if /i "%~1"=="en-es" ( set "REPO_SHA=4b002a4c7edd54a7ced58877258b87f7efd3f892" & set "SHA_ENC=03434edd1147e6c49e22066e9dc5888235e99cc35a6711d1c4ea5b06455d5da9" & set "SHA_DEC=58ee5ddd6e22d1693d8722b90c1486afb93700a4376cf28fd74175052ad530ae" & set "SHA_SPM=4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791" & set "SHA_VOC=b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163" & set "SHA_CFG=499eae1f97eeba63172fc884f92fd727ae803b7ceb79c0f653aa4b011152af2f" & set "SHA_GEN=b743baabb7da4c1a2f19fe558bd6b4c0c7c3b0762fcb5ca7a48fe5a2c2219803" )
if /i "%~1"=="fr-es" ( set "REPO_SHA=962338be51033b548c13dbb6f4da3ddb8c8aba0e" & set "SHA_ENC=946954149b0179a0fb60145a3ed85da2f58868ef2e6a442a1cb4301563b70ac3" & set "SHA_DEC=ff991f24d534a62db615697ed9555db80be28fbf9e5677d8ebb1f78c6aabc2c6" & set "SHA_SPM=74ffc930c4af87e3bdec6dde479eb36f05152e1a657ec65dfb923baf4b5d27a9" & set "SHA_VOC=00298f6b835a284fc55779eb3af674807e71984169682d5156ed92184b3b0f0a" & set "SHA_CFG=20fb838043a5bd522abc2582149dfa2a0e45debe298098ef147b4b525de4a2c0" & set "SHA_GEN=fa150ef0fb04d20c6c060d48d5137de791d79b1f55bb14b048c2d909691c9b58" )
if /i "%~1"=="it-es" ( set "REPO_SHA=0eba27fe6da2208231ea5e7047b0f62241ffc2bb" & set "SHA_ENC=3e0ef961235dc192d99555fe015ac0c28c0a93d006e98e6050a13dc45f45bb88" & set "SHA_DEC=147aa9f62b543cb7a7a119aabc89ce26b7defab212fb2486b2bff94e09986dce" & set "SHA_SPM=03264679b2a1831b20d3ef2cc946ac99e3acab74ad965d77c637e8253ea30cd3" & set "SHA_VOC=38a184f18ecef75da7e18105aeaeb0e3286cbfc66ab4c03a5238938c3fd1ee86" & set "SHA_CFG=d5ab0dee386c08e3d6cc7c497a08a663f7da3dfcbe7356e3faf47f4517d0fe88" & set "SHA_GEN=4831f8ae5acf40d1033b611c9f687ac1ba38490fe1f68c23eb75b01a7f347fb7" )
if /i "%~1"=="es-it" ( set "REPO_SHA=596c67cda7cb919f0d67221f3a31bd7df79f19d0" & set "SHA_ENC=9e4ba8017de817880e4ad24712015e5935147479d01c25af757af24d61e3fab0" & set "SHA_DEC=11ac94f23d5c31305d1ff16a8018292eec9b61d5514dd365de856bc6a744ef3f" & set "SHA_SPM=65513650404974598f0fb0a3156a243c12ad57c38fcc3367c2c6aef7ed4d3865" & set "SHA_VOC=38a184f18ecef75da7e18105aeaeb0e3286cbfc66ab4c03a5238938c3fd1ee86" & set "SHA_CFG=f26e937b831afa67c9c7476a18eeb0de132766b8d8ec607e225f00382e8d6c2d" & set "SHA_GEN=88796600a7a61d10be98e8993ba148186e7fa95a684e851e28106348cdf0229e" )
if /i "%~1"=="en-fr" ( set "REPO_SHA=28726206f80896b90035bd99cccd5cc1e151f916" & set "SHA_ENC=0a81bdba62f53223740a8c6c6f58e716eba8ea1f92dfa569caf27ed5e3b6a0f7" & set "SHA_DEC=333b244bce16023df04541c8cf9fd60aec9b0569da393c4b831d561897b0bda8" & set "SHA_SPM=173e9f493a668fe396d599e28d414a201193094e6ffd7a4678e5aab0f6d3d838" & set "SHA_VOC=f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d" & set "SHA_CFG=b522b73fcc86f77981349c1df2a2e041eed0dbcbea4acf2635019cf21d51ffc0" & set "SHA_GEN=f9a4824ec78c61b4a95afc43bbb6a9545a44ccf1c01d0963a286e799b9e7b256" )
if /i "%~1"=="fr-en" ( set "REPO_SHA=6b166a182780e118c997879d0ad5be4b53671644" & set "SHA_ENC=e727cb26ac6bf816394c49671af69c9ae5798868fed1e40849872415dffc1772" & set "SHA_DEC=73bc7ac8e29c42e6f212ebcc29a2991d3646a04aabb642c0036aa54b40e4e1a9" & set "SHA_SPM=78d0e717c77053f1c4b856d8661d9cb87c64f083a35418c087b9146300e4f585" & set "SHA_VOC=f2ba9c69ae20f96b8bd821239a9152be422394f980350b77907cffc183db5f2d" & set "SHA_CFG=6c2851f154d7b88c7767e4fdcf8a5694a36a456bfa6cbcde1b13fdbade3b56f6" & set "SHA_GEN=f9a4824ec78c61b4a95afc43bbb6a9545a44ccf1c01d0963a286e799b9e7b256" )
if /i "%~1"=="it-en" ( set "REPO_SHA=fd0b89b9c052adc1f2f64152f555aa17353728be" & set "SHA_ENC=a025d2d85c90da23880116b67175e43e71921d8d2bf446b9f1eacdc86015aa4c" & set "SHA_DEC=aebc2789cd2ef8062fbda020bac90b61e68458ba98a4c43cea63c1d2310ba2b8" & set "SHA_SPM=1bd307e2756991d470e4b40172147f7889b46a323b1a9a2150e66274825b1f21" & set "SHA_VOC=08e5b03ab20b2b9b85d41aed1b36dce2650afcb6e96274a06b7869b2e06884d5" & set "SHA_CFG=4b82a23b7a91b213a934db70d0a33712a739fdd7c5686b02d89642d7dcfc7ac4" & set "SHA_GEN=bab9fcae043547da07e13c701f77cf55b6b1517d6f73848c5c4476e7255da512" )
if /i "%~1"=="en-it" ( set "REPO_SHA=075406e3c8c2c30634d4a1bd8f00c21d9e162011" & set "SHA_ENC=b51c5110c7ba356ef01ee400d427afe162e657de1d7a2e9a40deedd811b49e6f" & set "SHA_DEC=f9db146ed7665ea7d437dc4df564e3af5df923366de4d52aaf2c4b4e3e4ae4f1" & set "SHA_SPM=2efff2c37e51842c2817a6770280979b5dd803cebbe2928e576d42a888f89537" & set "SHA_VOC=40c98ffc0013f2f09ed9127418131738ad9c2de4d8f7f52d52532332bb2bf78c" & set "SHA_CFG=1cf40ab3aa16e8b6ea7c9766981de1da705a161564c0d5ad187c1e62e5c8ee85" & set "SHA_GEN=15a4ad1f54640380c5119641a6a6247862bd32dc982b8170024d9d03eb3831a2" )
if /i "%~1"=="en-de" ( set "REPO_SHA=1ca130c44c4c5441ef16d48aae521a424ab644f7" & set "SHA_ENC=15834b45fabd2dfb8c6c029b3ca3e7289aeefd90ece798ce42bcf548d1bd3b8d" & set "SHA_DEC=8b46a825964cdd182fe47cc780f0fb87d357eae1f47cf20aa63c1c09be5b510c" & set "SHA_SPM=678f2a1177d8389f67b66299762dcc4fc567e89b07e212ba91b0c56daecf47ce" & set "SHA_VOC=d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44" & set "SHA_CFG=517955ebf66cd6523f9982851dd41771b74fb2d9c00b4933ba2922ac7a63336f" & set "SHA_GEN=cd16a899388283889c6e87b903c689ce73430aaa18335415f9d9ea770606538e" )
if /i "%~1"=="de-en" ( set "REPO_SHA=399dfd68706739fffd503f876093e455ae268a06" & set "SHA_ENC=4cedda8f8c89b72a42b3c6cd1e7a27f2de24457093e3bf80cb3e46829641fcd8" & set "SHA_DEC=4712800584b2d77c2f9e620bf29523e2b20b62f65ade5011ee01780e2b0ea5d3" & set "SHA_SPM=bbd1f495eea99c8e21ae086d9146e0fa7b096c3dfdd9ba07ab8b631889df5c9b" & set "SHA_VOC=d5acea957b265a78554999144459c5e391e0df525864edc8287bc090290baa44" & set "SHA_CFG=6754743ec4754957d8552dad869d1314f3af6626b67446ec4cebe5e2fbaa0fc4" & set "SHA_GEN=cd16a899388283889c6e87b903c689ce73430aaa18335415f9d9ea770606538e" )
if /i "%~1"=="es-de" ( set "REPO_SHA=7f493e4b81b684478396f37de4c1ebc28ecd5855" & set "SHA_ENC=bb5765b2b22eb48c2865c65098558cfd7e45a45f2f20aafb1cdc85a1f65c4de3" & set "SHA_DEC=cb6d365ceaefd8141ec6cc3dfa4e2c332d03ffc891ea732efb714e230a94cc2b" & set "SHA_SPM=d15fb47311fe1d385213350041a25dcb2f2b0ceb7d7102b7853b1405b33fd794" & set "SHA_VOC=d5789816a8a925181ad70fd1c452cd48d6658040e74208512ce18eee55e8e1f9" & set "SHA_CFG=269706ddaecabd11da6c6505e6b6b617a7ee06deb5cf3bc59ac65ca302c7994b" & set "SHA_GEN=04bb62d9d3684e5e142a440be771079f6e962e0a7682461266cb870eb3bb60c8" )
exit /b 0

:fetch
set "DEST=%~1"
set "FURL=%~2"
set "IS_OPT=%~3"
set "EXPECTED_SHA=%~4"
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
if not "!EXPECTED_SHA!"=="" (
    call :verify_sha256 "%DEST%.tmp" "!EXPECTED_SHA!" "!FNAME!"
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
