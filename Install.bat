@echo off
chcp 65001 >nul
echo Установка LanternPC...

set "INSTALL_DIR=%LOCALAPPDATA%\LanternPC"
if not exist "%INSTALL_DIR%" mkdir "%INSTALL_DIR%"

if exist "publish\LanternPC.exe" (
    copy /Y "publish\LanternPC.exe" "%INSTALL_DIR%\LanternPC.exe" >nul
) else (
    echo Сборка LanternPC...
    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "%INSTALL_DIR%"
)

powershell -NoProfile -Command "$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut([Environment]::GetFolderPath('Desktop') + '\LanternPC.lnk'); $s.TargetPath = '%INSTALL_DIR%\LanternPC.exe'; $s.WorkingDirectory = '%INSTALL_DIR%'; $s.Save()"

echo Готово! Ярлык LanternPC создан на Рабочем столе.
pause
