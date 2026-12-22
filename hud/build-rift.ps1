param([Parameter(Mandatory)][string]$Cs2)
$ErrorActionPreference = 'Stop'
$addon = 'csgo_addons\wcs2_preview\particles\wcs2'
$source = Join-Path $Cs2 "content\$addon"
$compiled = Join-Path $Cs2 "game\$addon"
New-Item -ItemType Directory -Force $source | Out-Null
# Compile the child first. The arrival system references it by resource name.
foreach ($name in 'rift_sparks','rift_depart','rift_arrive') {
    $file = "$name.vpcf"
    Copy-Item -LiteralPath "$PSScriptRoot\particles\wcs2\$file" -Destination $source -Force
    & "$Cs2\game\bin\win64\resourcecompiler.exe" -i "$source\$file" -r
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$compiled\$($file)_c")) {
        throw "Failed to compile $file"
    }
}
Write-Output "Compiled particles in $compiled"
