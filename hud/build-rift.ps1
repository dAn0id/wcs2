param([Parameter(Mandatory)][string]$Cs2)
$ErrorActionPreference = 'Stop'
$addon = 'csgo_addons\wcs2_preview\particles\wcs2'
$source = Join-Path $Cs2 "content\$addon"
$compiled = Join-Path $Cs2 "game\$addon"
New-Item -ItemType Directory -Force $source | Out-Null
# Build the original sprite textures before compiling the particle systems.
Copy-Item "$PSScriptRoot\materials" (Join-Path $Cs2 'content\csgo_addons\wcs2_preview') -Recurse -Force
foreach ($texture in Get-ChildItem "$PSScriptRoot\materials\wcs2" -Filter '*.vtex') {
    $inputFile = Join-Path $Cs2 "content\csgo_addons\wcs2_preview\materials\wcs2\$($texture.Name)"
    & "$Cs2\game\bin\win64\resourcecompiler.exe" -i $inputFile -r
    if ($LASTEXITCODE) { throw "Failed to compile $inputFile" }
}
# Compile referenced child systems before their parents.
$children = @('rift_sparks','shards','feathers','rubble')
$others = Get-ChildItem "$PSScriptRoot\particles\wcs2" -Filter '*.vpcf' |
    Select-Object -ExpandProperty BaseName | Where-Object { $_ -notin $children }
foreach ($name in $children + $others) {
    $file = "$name.vpcf"
    Copy-Item -LiteralPath "$PSScriptRoot\particles\wcs2\$file" -Destination $source -Force
    & "$Cs2\game\bin\win64\resourcecompiler.exe" -i "$source\$file" -r
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$compiled\$($file)_c")) {
        throw "Failed to compile $file"
    }
}
Write-Output "Compiled particles in $compiled"
