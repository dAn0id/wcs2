param([Parameter(Mandatory)][string]$Cs2)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Cs2 'content\csgo_addons\wcs2_preview'
New-Item -ItemType Directory -Force $root | Out-Null
Copy-Item "$PSScriptRoot\panorama" $root -Recurse -Force
foreach ($ext in 'svg','css','xml') {
    foreach ($file in Get-ChildItem "$root\panorama" -Recurse -Filter "*.$ext") {
        & "$Cs2\game\bin\win64\resourcecompiler.exe" -i $file.FullName -r
        if ($LASTEXITCODE) { throw "Compile failed for $file" }
    }
}
