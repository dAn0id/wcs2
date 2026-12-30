# Local Panorama acceptance

Use this checklist for WCS2 4.0.0 HUD changes. See the [operator guide](Menus.md) for dashboard changes.

## Windows build

Use PowerShell 7, .NET 10 and CS2 Workshop Tools from the repository root. Verify that the baseline is the current Workshop package. Omit `-HudOnly` for a combined menu and HUD build.

```powershell
$steam = 'E:\SteamLibrary\steamapps'
$cs = Join-Path $steam 'common\Counter-Strike Global Offensive'
$old = Join-Path $steam 'workshop\content\730\3861001356\3861001356_dir.vpk'
$build = Join-Path $env:TEMP ("wcs2-ui-" + [guid]::NewGuid())
dotnet test src/WCS2.sln -c Release
if ($LASTEXITCODE) { throw 'Review test failures before release' }
dotnet publish src/WCS2/WCS2.csproj -c Release -r linux-x64 --no-self-contained -o "$build/server/WCS2"
if ($LASTEXITCODE) { throw 'Linux bundle' }
./hud/build-menus.ps1 -Cs2 $cs -Destination "$build/client" -Baseline $old -HudOnly
Get-Content "$build/client/diff.json"
Get-FileHash "$build/client/package/*.vpk", "$build/server/WCS2/WCS2.dll"
```

Review diff.json for unexpected changes. [Historical local results](https://github.com/dAn0id/wcs2/blob/v3.9.1/hud/Panorama-Acceptance.md#local-results) refer to an earlier build.

## Live acceptance

1. Use an isolated Linux test server and two restarted clients. Mount only one package with these paths. Test old plugin with new package, new plugin with old package in mode 1 and both new components in mode 2.
2. Check !wcs, !wcsclose, !spendskills, !shop, !settings, !wcsadmin, wcs_hud_status, wcs_ui_status, models and Human Rift. Test long German labels, two languages, different pages, permission removal, reconnect, map change, hover and cursor release at 4:3, 16:9 and 21:9.
3. Repeat the operator example with wcs_reload validate and wcs_reload in game. Capture screenshots and hashes before and after.
4. With UI 2 and the dashboard enabled, check Arcane on a new profile. Cycle through all [four designs](../MANUAL.md#hud-designs). Reconnect and verify the saved choice overrides the server default.
5. While alive, verify eight sample shop icons and up to eight tiles per effect row. Leave HUD and verify the original inventory and effects. Test visibility switches, Classic position conflicts and separate Arcane, Eclipse and Totem Weekly positions.
6. Check both compact designs at 1080p and 4K. Buy the first item and remove the last. Verify that effects move up and back down and that the CS2 buy menu hides all panels.
7. Only after approval, back up the existing item and update it. Keep 3861001356 in mm_extra_addons only and mm_addon_mount_download at 1 in game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg. Restart clients and verify assets before enabling version 2.
8. For rollback, select version 1 and reload. Restore the previous package on the same item if approved. Preserve player data and custom configuration.
