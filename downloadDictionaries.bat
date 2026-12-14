@echo off
setlocal EnableExtensions EnableDelayedExpansion
rem ============================================================
rem  downloadDictionaries.bat
rem  Descarga diccionarios StarDict (FreeDict y Wiktionary/WikDict)
rem  y los extrae en  dictionaries\<nombre>\
rem  Requiere Windows 10/11 (usa curl.exe, tar.exe y powershell.exe).
rem ============================================================

set "OUT=%~dp0dictionaries"
set "DICTS="
set "FORCE=0"
set "DO_LIST=0"
set "ALL_DICTS=eng-spa spa-eng wikdict-en-es wikdict-es-en wikt-es wikt-en"

if "%~1"=="" goto :usage

:parse
if "%~1"=="" goto :after_parse
set "A=%~1"
if /i "%A%"=="-h"       goto :usage
if /i "%A%"=="--help"   goto :usage
if /i "%A%"=="/?"       goto :usage
if /i "%A%"=="-list"    ( set "DO_LIST=1" & shift & goto :parse )
if /i "%A%"=="-force"   ( set "FORCE=1"   & shift & goto :parse )
if /i "%A%"=="-appdata" ( set "OUT=%APPDATA%\LupasReader\dictionaries" & shift & goto :parse )
if /i "%A%"=="-o" (
    if "%~2"=="" ( echo [ERROR] -o necesita una carpeta. & exit /b 1 )
    set "OUT=%~2"
    shift & shift & goto :parse
)
if /i "%A%"=="-all" (
    set "DICTS=!DICTS! %ALL_DICTS%"
    shift & goto :parse
)
set "VALID=0"
for %%D in (eng-spa spa-eng wikdict-en-es wikdict-es-en wikt-es wikt-en) do if /i "%A%"=="%%D" (
    set "DICTS=!DICTS! %%D"
    set "VALID=1"
)
if "!VALID!"=="0" (
    echo [ERROR] Diccionario no reconocido: %A%
    echo         Usa -list para ver los diccionarios disponibles.
    exit /b 1
)
shift & goto :parse

:after_parse
if "!DO_LIST!"=="1" goto :list
if "!DICTS!"=="" ( echo [ERROR] No se ha indicado ningun diccionario. & goto :usage )

where curl.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra curl.exe. Necesitas Windows 10 o superior. & exit /b 1 )
where tar.exe >nul 2>nul
if errorlevel 1 ( echo [ERROR] No se encuentra tar.exe. Necesitas Windows 10 ^(1803^) o superior. & exit /b 1 )

set "FAILED=0"
for %%D in (!DICTS!) do call :download_one %%D
echo.
if "!FAILED!"=="0" ( echo Terminado correctamente. Carpeta: %OUT% ) else ( echo Terminado con !FAILED! error^(es^). & exit /b 1 )
exit /b 0

:download_one
set "DID=%~1"
set "DEST=%OUT%\%DID%"
if "!FORCE!"=="0" (
    dir /b /s "!DEST!\*.ifo" >nul 2>nul
    if not errorlevel 1 (
        echo [SALTADA] %DID% ya existe en "!DEST!"
        exit /b 0
    )
)

echo.
echo [DESCARGA] %DID% ...
if not exist "!DEST!" mkdir "!DEST!"

set "PS1=!DEST!\_dl_dict.ps1"
(
    echo param^([string]$id, [string]$dest^)
    echo $ErrorActionPreference = 'Stop'
    echo function Get-FreeDictUrl^([string]$pair^) {
    echo   $db = Invoke-RestMethod 'https://freedict.org/freedict-database.json'
    echo   $entry = $db ^| Where-Object { $_.name -eq $pair } ^| Select-Object -First 1
    echo   if ^(-not $entry^) { throw "No encontrado $pair en freedict-database.json" }
    echo   $rel = $entry.releases ^| Where-Object { $_.platform -eq 'stardict' } ^| Select-Object -First 1
    echo   if ^(-not $rel^) { throw "Sin release stardict para $pair" }
    echo   return $rel.URL
    echo }
    echo function Get-WiktUrl^([string]$lang^) {
    echo   $rel = Invoke-RestMethod 'https://api.github.com/repos/xxyzz/wiktionary_stardict/releases/latest' -Headers @{ 'User-Agent' = 'LupasReader' }
    echo   $tag = $rel.tag_name
    echo   if ^(-not $tag^) { throw "No se pudo obtener la ultima version de xxyzz/wiktionary_stardict" }
    echo   return "https://huggingface.co/buckets/xxyzz/wiktionary_stardict/resolve/$tag/$lang/$lang-$lang.tar.zst?download=true"
    echo }
    echo $url = switch ^($id^) {
    echo   'eng-spa'       { Get-FreeDictUrl 'eng-spa' }
    echo   'spa-eng'       { Get-FreeDictUrl 'spa-eng' }
    echo   'wikdict-en-es' { 'https://download.wikdict.com/dictionaries/stardict/wikdict-en-es.zip' }
    echo   'wikdict-es-en' { 'https://download.wikdict.com/dictionaries/stardict/wikdict-es-en.zip' }
    echo   'wikt-es'       { Get-WiktUrl 'es' }
    echo   'wikt-en'       { Get-WiktUrl 'en' }
    echo }
    echo $ext = if ^($url -match '\.tar\.zst^(\?^|$^)'^) { '.tar.zst' } elseif ^($url -match '\.tar\.xz^(\?^|$^)'^) { '.tar.xz' } elseif ^($url -match '\.tar\.bz2^(\?^|$^)'^) { '.tar.bz2' } elseif ^($url -match '\.tar\.gz^(\?^|$^)'^) { '.tar.gz' } else { '.zip' }
    echo $arc = Join-Path $dest ^('dict_tmp' + $ext^)
    echo Write-Host ^('  URL: ' + $url^)
    echo ^& curl.exe -L --fail --retry 3 -# -o $arc $url
    echo if ^($LASTEXITCODE -ne 0^) { throw 'Fallo curl al descargar' }
    echo ^& tar.exe -xf $arc -C $dest
    echo $err = $LASTEXITCODE
    echo Remove-Item $arc -Force -ErrorAction SilentlyContinue
    echo if ^($err -ne 0^) { throw 'Fallo tar al extraer' }
    echo $topIfo = Get-ChildItem -Path $dest -Filter '*.ifo' -File -ErrorAction SilentlyContinue
    echo if ^(-not $topIfo^) {
    echo   $sub = Get-ChildItem -Path $dest -Directory ^| Where-Object { Get-ChildItem -Path $_.FullName -Filter '*.ifo' -File -ErrorAction SilentlyContinue } ^| Select-Object -First 1
    echo   if ^($sub^) {
    echo     $tmpDir = Join-Path $dest '_extract_tmp'
    echo     Rename-Item -Path $sub.FullName -NewName '_extract_tmp'
    echo     Get-ChildItem -Path $tmpDir -Force ^| Move-Item -Destination $dest -Force
    echo     Remove-Item -Path $tmpDir -Force -ErrorAction SilentlyContinue
    echo   }
    echo }
) > "!PS1!"

powershell -NoProfile -ExecutionPolicy Bypass -File "!PS1!" "%DID%" "!DEST!"
set "PS_ERR=%errorlevel%"
if exist "!PS1!" del "!PS1!" >nul 2>nul

if not "%PS_ERR%"=="0" (
    echo [ERROR] Fallo al descargar o extraer %DID%.
    set /a FAILED+=1
    exit /b 1
)

echo [OK] !DEST!
exit /b 0

:list
echo Diccionarios disponibles ^(formato StarDict^):
echo   eng-spa         FreeDict Ingles -^> Espanol ^(GPLv2+^)
echo   spa-eng         FreeDict Espanol -^> Ingles ^(GPLv2+^)
echo   wikdict-en-es   WikDict/Wiktionary Ingles -^> Espanol ^(CC BY-SA 4.0^)
echo   wikdict-es-en   WikDict/Wiktionary Espanol -^> Ingles ^(CC BY-SA 4.0^)
echo   wikt-es         Wiktionary Espanol completo con definiciones y sinonimos ^(CC BY-SA 4.0^)
echo   wikt-en         Wiktionary Ingles completo con definiciones y sinonimos ^(CC BY-SA 4.0^)
exit /b 0

:usage
echo.
echo Uso: downloadDictionaries.bat [diccionarios^|-all] [opciones]
echo.
echo   eng-spa spa-eng       Diccionarios FreeDict EN^<-^>ES
echo   wikdict-en-es         WikDict EN-^>ES ^(Wiktionary^)
echo   wikdict-es-en         WikDict ES-^>EN ^(Wiktionary^)
echo   wikt-es / wikt-en     Wiktionary monolingue ^(definiciones + sinonimos^)
echo   -all                  Descarga todos ^(eng-spa, spa-eng, wikdict-en-es, wikdict-es-en, wikt-es, wikt-en^)
echo   -appdata              Guarda en %%APPDATA%%\LupasReader\dictionaries\
echo   -o ^<carpeta^>          Carpeta de destino ^(por defecto: .\dictionaries^)
echo   -force                Vuelve a descargar aunque ya exista
echo   -list                 Muestra la lista de diccionarios
echo   -h                    Muestra esta ayuda
echo.
echo AVISO: revisa las licencias ^(GPL / CC BY-SA 4.0^) en THIRD-PARTY-NOTICES.txt.
exit /b 0
