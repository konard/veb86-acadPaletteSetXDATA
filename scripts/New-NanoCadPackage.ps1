param([Parameter(Mandatory)] [string] $Version)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$stage = "$root/artifacts/nanoCAD"
$zip = "$root/artifacts/release/ncadPaletteSetXDATA-24-26-v$Version.zip"
$test = "$root/artifacts/nanoCAD-test"
foreach ($folder in $stage, $test) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    New-Item $folder -ItemType Directory | Out-Null
}
Copy-Item "$root/installer/nanoCAD/*", "$root/LICENSE" $stage
foreach ($api in 24, 25, 26) {
    dotnet build "$root/experiments/AcadPaletteSetXData.WpfSmoke" -c Release -p:UseReleaseAssembly=true -p:NanoCadVersion=$api -p:Version=$Version
    if ($LASTEXITCODE) { throw "nanoCAD $api build failed" }
    $dll = "$root/src/ncadPaletteSetXDATA/bin/Release/net6.0-windows/ncadPaletteSetXDATA.dll"
    $sdk = "$HOME/.nuget/packages/modplus.nanocad.api.$api/2.0.0/lib/net6.0"
    dotnet run --project "$root/experiments/NanoCadApiCheck" -c Release -- $sdk $dll
    if ($LASTEXITCODE) { throw "nanoCAD $api API check failed" }
    & "$root/experiments/AcadPaletteSetXData.WpfSmoke/bin/ReleaseAssembly/Release/net6.0-windows/AcadPaletteSetXData.WpfSmoke.exe" "$root/artifacts/screenshots/nanoCAD$api"
    if ($LASTEXITCODE) { throw "nanoCAD $api WPF check failed" }
    $target = New-Item "$stage/AppData/Roaming/AcadPaletteSetXData/nanoCAD$api" -ItemType Directory -Force
    Copy-Item $dll $target.FullName
}
New-Item (Split-Path $zip) -ItemType Directory -Force | Out-Null
Compress-Archive -Path "$stage/*" -DestinationPath $zip -Force
Expand-Archive $zip "$test/unpacked"
$oldAppData = $env:APPDATA
try {
    $env:APPDATA = "$test/profile"
    & "$test/unpacked/install.cmd"
    if ($LASTEXITCODE) { throw 'nanoCAD installation failed' }
    foreach ($api in 24, 25, 26) {
        $path = "AcadPaletteSetXData/nanoCAD$api/ncadPaletteSetXDATA.dll"
        if ((Get-FileHash "$env:APPDATA/$path").Hash -ne (Get-FileHash "$stage/AppData/Roaming/$path").Hash) {
            throw "Incorrect nanoCAD $api installation"
        }
    }
} finally {
    $env:APPDATA = $oldAppData
}
