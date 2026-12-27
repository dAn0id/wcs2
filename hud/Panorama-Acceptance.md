# Local Panorama acceptance

Based on WCS2 v3.6.12 (c9476d7). The first stage used the original six-row list without changing the Workshop layout. Version 2 uses the same server-side callbacks, paging and permission checks with a separate XML path. See the [operator guide](Menus.md).

## Windows build

Use PowerShell 7, Python 3.10+, .NET 10 and CS2 Workshop Tools from the repository root. Verify the baseline against the intended published version first. The local test used the installed copy of 3861001356. Steam freshness was not checked.

```powershell
$steam = 'E:\SteamLibrary\steamapps'
$cs = Join-Path $steam 'common\Counter-Strike Global Offensive'
$old = Join-Path $steam 'workshop\content\730\3861001356\3861001356_dir.vpk'
$build = Join-Path $env:TEMP ("wcs2-ui-" + [guid]::NewGuid())
python hud/generate-menus.py
if ($LASTEXITCODE) { throw 'Generator' }
dotnet test src/WCS2.sln -c Release
if ($LASTEXITCODE) { throw 'Review test failures before release' }
dotnet publish src/WCS2/WCS2.csproj -c Release -r linux-x64 --no-self-contained -o "$build/server/WCS2"
if ($LASTEXITCODE) { throw 'Linux bundle' }
./hud/build-menus.ps1 -Cs2 $cs -Destination "$build/client" -Baseline $old
Get-Content "$build/client/diff.json"
Get-FileHash "$build/client/package/*.vpk", "$build/server/WCS2/WCS2.dll"
```

The diagnostic build ran the individual steps after comparing Windows failures against the original commit. Each build uses isolated content and game directories listed in build-paths.txt. The script leaves wcs2_preview and the Steam copy untouched. MenuPack checks the original VPK, adds compiled resources and verifies every entry after writing. baseline.json and candidate.json list paths, sizes and SHA-256 values. diff.json records changes. Only package contains the VPK pair.

## Local results

- Windows .NET 10.0.405. All 351 menu and Panorama tests passed. The skill palette test covered 96 motifs in four colors with two trigger types. Full suite passed 3457 with nine failures. The same nine failed on c9476d7 with 3444 passing. Five Source2TraceEngineTests, two EngineBranchTests, one UpdateServiceCoreTests and one TelemetryConnectorTests case remain open.
- Linux x64 package built with five menu definitions, ui.json and 21 races under defaults. No active configs directory. The seeding test preserved customized JSON.
- CS2 compiled 58 icons, two XML layouts and two stylesheets. The earlier XML and CSS compiler logs also reported Leaked KeyValues blocks. Live impact remains unknown.
- 439 entries, 377 originals unchanged, 62 additions. The 108 original skill and shop resources are reused from the baseline. Normalized source paths do not change these existing compiled bytes. The M/L/Z restriction is a conservative authoring convention. Compiler success alone does not establish client rendering support.
- ReloadRebindsRowsAndKeepsLastGoodPages exercised validation, reordering, a new page, invalid links, stale clicks and navigation using simulated controllers and displays. Both VPK files and both DLLs had identical hashes before and after the no-build test.

| File | SHA-256 |
| --- | --- |
| 3861001356_000.vpk | B5348E3DF6CA0FD39AE1148B900F787F15320E30836365D7F07B69C40E39B300 |
| 3861001356_dir.vpk | AF258A4B63C28F0506C143BF360E757406DE16B69E595E5467D78B45DE96244E |
| Linux WCS2.dll | 893600986D62E0F39DB3B94C3B560B1990D4763ABCE8DA2E35AD9963AC813829 |
| Test WCS2.dll | 8790C9A8C146CB9E4D1DA078D89DF6F82D73AED33A4247663AEFE56F0C212D70 |

## Pending live acceptance

1. Use an isolated Linux test server and two restarted clients. Mount only one package with these paths. Test old plugin with new package, new plugin with old package in mode 1 and both new components in mode 2.
2. Check !wcs, !wcsclose, !spendskills, !shop, !settings, !wcsadmin, wcs_hud_status, wcs_ui_status, models and Human Rift. Test long German labels, two languages, different pages, permission removal, reconnect, map change, hover and cursor release at 4:3, 16:9 and 21:9.
3. Repeat the operator example with wcs_reload validate and wcs_reload in game. Capture screenshots and hashes before and after.
4. Only after approval, back up the existing item and update it. Keep 3861001356 in mm_extra_addons only and mm_addon_mount_download at 1 in game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg. Restart clients and verify assets before enabling version 2.
5. For rollback, select version 1 and reload. Restore the previous package on the same item if approved. Preserve player data and custom configuration.
