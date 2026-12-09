@echo off
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/win-x64-standalone -p:DebugType=none -p:DebugSymbols=false
pause
