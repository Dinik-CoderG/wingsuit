@echo off
rem Builds a folder that runs on a PC without .NET installed.
dotnet publish -c Release -r win-x64 --self-contained true -o publish
if errorlevel 1 (
  echo Build failed.
) else (
  echo Done. Zip the "publish" folder to share it.
)
pause
