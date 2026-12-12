@echo off
rem pushd maps a UNC path (e.g. \\wsl.localhost\...) to a temporary drive; cd cannot.
pushd "%~dp0"
dotnet publish src\ARTimes\ARTimes.csproj ^
  -c Release ^
  -r win-x64 ^
  --no-self-contained ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -o publish
if errorlevel 1 (
  echo.
  echo Build failed.
  popd
  pause
  exit /b 1
)
echo.
echo Done. Output in .\publish\
popd
