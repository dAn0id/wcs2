param([Parameter(Mandatory)][string]$Cs2)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Cs2 'content\csgo_addons\wcs2_preview'
New-Item -ItemType Directory -Force $root | Out-Null
Copy-Item "$PSScriptRoot\panorama" $root -Recurse -Force
foreach ($ext in 'svg','css','xml') {
    foreach ($source in Get-ChildItem "$PSScriptRoot\panorama" -Recurse -Filter "*.$ext") {
        $relative = $source.FullName.Substring($PSScriptRoot.Length + 1)
        if ($relative -notmatch '^panorama[\\/](images|styles|layout)[\\/]custom_game[\\/]') { throw "Invalid addon path: $relative" }
        $file = Get-Item -LiteralPath (Join-Path $root $relative)
        & "$Cs2\game\bin\win64\resourcecompiler.exe" -i $file.FullName -r
        if ($LASTEXITCODE) { throw "Compile failed for $file" }
    }
}
