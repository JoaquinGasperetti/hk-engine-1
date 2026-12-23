@echo off
setlocal
pushd "%~dp0"
dotnet run --project "desktop\HkEngine.Studio\HkEngine.Studio.csproj" --configuration Release
if errorlevel 1 pause
popd
endlocal
