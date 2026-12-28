@echo off
setlocal
cd /d "%~dp0"
dotnet build Client\HideoutFleaBuyer.Client.csproj -c Release || goto :fail
dotnet build Server\HideoutFleaBuyer.Server.csproj -c Release || goto :fail

if exist dist rmdir /s /q dist
mkdir dist\BepInEx\plugins\HideoutFleaBuyer || goto :fail
mkdir dist\SPT_Runtime\user\mods\HideoutFleaBuyer || goto :fail
copy /y Client\bin\Release\HideoutFleaBuyer.Client.dll dist\BepInEx\plugins\HideoutFleaBuyer\ >nul || goto :fail
copy /y Server\bin\Release\HideoutFleaBuyer.Server.dll dist\SPT_Runtime\user\mods\HideoutFleaBuyer\ >nul || goto :fail

powershell -NoProfile -Command "Compress-Archive -Force -Path 'dist\BepInEx','dist\SPT_Runtime' -DestinationPath 'HideoutFleaBuyer-1.1.0_SPT5.zip'" || goto :fail
echo.
echo Done: HideoutFleaBuyer-1.1.0_SPT5.zip
echo Extract it into your SPT folder.
pause
exit /b 0

:fail
echo.
echo Build failed. Copy the errors above and send them.
pause
exit /b 1
