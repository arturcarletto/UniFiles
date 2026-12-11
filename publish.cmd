@echo off
setlocal
cd /d "%~dp0"
if not defined UNIFILES_RUNTIME_VERSION set "UNIFILES_RUNTIME_VERSION=10.0.16"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
if not defined UNIFILES_PUBLISH_DIR set "UNIFILES_PUBLISH_DIR=%~dp0app\release"
dotnet publish src\UniFiles\UniFiles.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:TargetLatestRuntimePatch=true -p:DebugType=None -o "%UNIFILES_PUBLISH_DIR%"
exit /b %errorlevel%
