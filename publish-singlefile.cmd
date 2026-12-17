@echo off
rem Builds a self-contained single-file Windows x64 executable.
rem Output: src\JsonEditor\JsonEditor.App\bin\Release\net10.0-windows\win-x64\publish\JsonEditor.exe
cd /d "%~dp0"
dotnet publish src\JsonEditor\JsonEditor.App -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true
echo.
echo Published to src\JsonEditor\JsonEditor.App\bin\Release\net10.0-windows\win-x64\publish\
