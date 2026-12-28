param([Parameter(Mandatory)][string]$Cs2, [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Baseline, [switch]$MenusOnly, [switch]$HudOnly)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $Cs2 'game\bin\win64\resourcecompiler.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw "Missing $compiler" }
if (!(Test-Path -LiteralPath $Baseline -PathType Leaf)) { throw "Missing $Baseline" }
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new output directory' }
$addon = "csgo_addons\wcs2_local_$([guid]::NewGuid().ToString('N').Substring(0,10))"
$source = Join-Path $Cs2 "content\$addon"
$game = Join-Path $Cs2 "game\$addon"
New-Item -ItemType Directory -Path $Destination,$source,$game | Out-Null
$Destination = (Resolve-Path -LiteralPath $Destination).Path
Copy-Item -LiteralPath "$PSScriptRoot\panorama" -Destination $source -Recurse
@($source,$game) | Set-Content "$Destination\build-paths.txt"
$inputs = @(Get-ChildItem "$source\panorama\images\custom_game\wcs2_ui\*.svg") +
    @(Get-Item "$source\panorama\styles\custom_game\wcs2_menus_v2.css", "$source\panorama\layout\custom_game\wcs2_menus_v2.xml",
        "$source\panorama\styles\custom_game\wcs2_hud_v2.css", "$source\panorama\layout\custom_game\wcs2_hud_v2.xml")
$packOptions = @()
if ($HudOnly) {
    if ($MenusOnly) { throw 'Choose only one patch mode' }
    $inputs = @($inputs | Where-Object BaseName -in 'wcs2_menus_v2','wcs2_hud_v2','mini_cart','mini_mag','mini_heart','mini_shield','mini_vector','mini_runes')
    $packOptions = @('--hud-only')
}
if ($MenusOnly) {
    $inputs = @($inputs | Where-Object BaseName -eq 'wcs2_menus_v2')
    $packOptions = @('--menus-only')
}
foreach ($inputFile in $inputs) {
    & $compiler -i $inputFile.FullName -r *> "$Destination\$($inputFile.Name).log"
    if ($LASTEXITCODE) { throw "Compile failed for $inputFile" }
}
dotnet run --project "$PSScriptRoot\MenuPack" -c Release -- $Baseline $game $Destination @packOptions
if ($LASTEXITCODE) { throw 'MenuPack failed' }
