@echo off
dotnet publish src/LupasReader/LupasReader.csproj -c Release -r win-x64 --self-contained false -o publish/win-x64-framework
pause