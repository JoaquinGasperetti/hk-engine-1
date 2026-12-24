@echo off
setlocal
pushd "%~dp0"
dotnet publish "HkEngine.Runtime\HkEngine.Runtime.csproj" --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "publish\runtime"
if errorlevel 1 (
  echo Fallo la publicacion del runtime. Revisa que .NET SDK 10 o superior este disponible.
  pause
  exit /b 1
)
echo Runtime listo en desktop\publish\runtime\HkEngine.Runtime.exe
popd
endlocal
