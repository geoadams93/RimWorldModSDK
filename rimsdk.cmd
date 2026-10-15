@echo off
rem Runs the rimsdk tool (building it first if needed). Example: rimsdk new MyMod --output ..\MyMod
setlocal
if not exist "%~dp0artifacts\tool\rimsdk.dll" (
  dotnet build "%~dp0src\RimSdk.Tool\RimSdk.Tool.csproj" -c Release -nologo -v:q 1>&2 || exit /b 1
)
dotnet "%~dp0artifacts\tool\rimsdk.dll" %*
