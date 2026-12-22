@echo off
setlocal
if not defined APPDATA exit /b 1
for %%V in (24 25 26) do (
    if not exist "%APPDATA%\AcadPaletteSetXData\nanoCAD%%V\" mkdir "%APPDATA%\AcadPaletteSetXData\nanoCAD%%V" || exit /b 1
    copy /Y "%~dp0AppData\Roaming\AcadPaletteSetXData\nanoCAD%%V\ncadPaletteSetXDATA.dll" "%APPDATA%\AcadPaletteSetXData\nanoCAD%%V\" || exit /b 1
)
echo NETLOAD: %APPDATA%\AcadPaletteSetXData\nanoCADxx\ncadPaletteSetXDATA.dll
