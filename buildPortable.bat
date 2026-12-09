@echo off
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64-portable -p:DebugType=none -p:DebugSymbols=false
pause
