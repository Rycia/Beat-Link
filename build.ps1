$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Confirm-BuildStep {
    if ($LASTEXITCODE -ne 0) { throw "Build step failed ($LASTEXITCODE)" }
}
if (!(Test-Path vendor/link)) {
    git clone https://github.com/Ableton/link.git vendor/link
    Confirm-BuildStep
}
git -C vendor/link checkout fd3cc12552995f16dd91109b4122fd02d8594f9f
Confirm-BuildStep
git -C vendor/link submodule update --init --recursive
Confirm-BuildStep
if (!(Test-Path vendor/cloudflared.exe)) {
    Invoke-WebRequest https://github.com/cloudflare/cloudflared/releases/download/2026.12.2/cloudflared-windows-amd64.exe -OutFile vendor/cloudflared.exe
}
if ((Get-FileHash vendor/cloudflared.exe).Hash -ne '6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264') {
    throw 'Unexpected cloudflared checksum'
}
Copy-Item notices/cloudflared.txt vendor/cloudflared-LICENSE.txt
cmake -S . -B native -G 'Visual Studio 17 2022' -A x64
Confirm-BuildStep
cmake --build native --config Release
Confirm-BuildStep
dotnet run --project tests -c Release -r win-x64 --self-contained
Confirm-BuildStep
$version = ([xml](Get-Content app/BeatBridge.csproj -Raw)).Project.PropertyGroup.Version
$folder = "out/$version/Beat-Link"
dotnet publish app -c Release -r win-x64 --self-contained -o $folder -p:DebugType=None
Confirm-BuildStep
Copy-Item README.md,LICENSE $folder
New-Item -ItemType Directory -Force "$folder/notices" | Out-Null
Copy-Item notices/* "$folder/notices" -Force
Compress-Archive -Path $folder -DestinationPath "out/Beat-Link-$version-win-x64.zip" -Force
