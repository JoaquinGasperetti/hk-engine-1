@echo off
setlocal
pushd "%~dp0"
dotnet publish "HkEngine.Studio\HkEngine.Studio.csproj" --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -o "publish\win-x64"
if errorlevel 1 (
  echo Fallo la publicacion. Revisa que .NET SDK 10 o superior y los paquetes NuGet esten disponibles.
  pause
  exit /b 1
)
echo Aplicacion lista en desktop\publish\win-x64\HkEngine.Studio.exe
popd
endlocal
