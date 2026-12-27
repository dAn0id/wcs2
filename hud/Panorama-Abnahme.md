# Lokale Abnahme der dynamischen Menüs

Grundlage ist WCS2 v3.6.12 auf c9476d7. Das bisherige Hauptmenü hat feste IDs. Bei Listen erzeugt WcsMenuService bereits ItemOptions pro Spieler. PanoramaList speichert Seite und Vorgänger. PanoramaMenus prüft die aktive Ansicht und übersetzt listPick0 bis listPick5 in eine Position. Die neuen Seiten nutzen genau diesen Weg und dieselben Handler im klassischen Menü. Etappe 1 blieb vollständig auf dem alten Layout. Eine [Anleitung mit JSON-Beispiel](Menus.md) zeigt den Betrieb.

## Reproduzierbarer Windows-Build

Im Repo-Stamm mit PowerShell 7, Python 3.10+, .NET 10 und CS2 Workshop Tools ausführen. Für jeden Lauf ein neues Ziel wählen. Vorher die lokale Referenz gegen das gewünschte veröffentlichte Paket prüfen. Der Test hier verwendete die installierte Kopie von 3861001356. Der aktuelle Stand bei Steam wurde nicht separat verifiziert.

```powershell
$steam = 'E:\SteamLibrary\steamapps'
$cs = Join-Path $steam 'common\Counter-Strike Global Offensive'
$old = Join-Path $steam 'workshop\content\730\3861001356\3861001356_dir.vpk'
$build = Join-Path $env:TEMP ("wcs2-ui-" + [guid]::NewGuid())
python hud/generate-menus.py
if ($LASTEXITCODE) { throw 'Generator' }
dotnet test src/WCS2.sln -c Release
if ($LASTEXITCODE) { throw 'Testfehler vor Freigabe prüfen' }
dotnet publish src/WCS2/WCS2.csproj -c Release -r linux-x64 --no-self-contained -o "$build/server/WCS2"
if ($LASTEXITCODE) { throw 'Linux-Bundle' }
./hud/build-menus.ps1 -Cs2 $cs -Destination "$build/client" -Baseline $old
Get-Content "$build/client/diff.json"
Get-FileHash "$build/client/package/*.vpk", "$build/server/WCS2/WCS2.dll"
```

Der lokale Diagnoselauf hat nach dem separaten Vergleich mit dem unveränderten Ausgangsstand die Build-Schritte einzeln ausgeführt. Eine Freigabe steht aus. Das Skript legt pro Lauf getrennte Verzeichnisse unter content und game an. Die Pfade stehen in build-paths.txt. Es überschreibt weder wcs2_preview noch die Steam-Kopie. Es kompiliert ausschließlich die zwölf Ergänzungen. Die bisherigen HUD- und Rift-Skripte würden andere Ressourcen neu bauen und sind für diesen reinen Zusatz unnötig. MenuPack liest die bestehende VPK mit ValvePak, prüft Originale und Icon-Pfade, ergänzt nur die freigegebenen kompilierten Dateien und vergleicht nach erneutem Einlesen alle Bytes. baseline.json und candidate.json enthalten Pfad, Größe und SHA-256. diff.json enthält die Änderungen. Nur package enthält das VPK-Paar.

## Ausgeführte Prüfungen

- Windows mit .NET 10.0.405. 351 Menü- und Panorama-Tests erfolgreich, darunter zwölf neue Fälle. Gesamtlauf 3456 erfolgreich und neun Fehler. Auf c9476d7 waren dieselben neun Fälle rot, bei 3444 erfolgreichen Tests. Betroffen sind fünf Source2TraceEngineTests, zwei EngineBranchTests sowie je ein Test aus UpdateServiceCoreTests und TelemetryConnectorTests. Ein grüner Linux-Testlauf steht aus.
- Linux-x64-Bundle gebaut und geprüft. Fünf Menüs, ui.json und 21 Rassen liegen bei den Defaults. Kein aktives configs-Verzeichnis. Seed-Test erhält eigene JSON-Dateien.
- Resourcecompiler meldete zwölf erfolgreiche Builds ohne Fehlschläge. In den CSS/XML-Logs steht zusätzlich „Leaked KeyValues blocks: 606“. Die Auswirkung im Spiel ist ungeprüft.
- 377 Originaleinträge unverändert, zwölf hinzugefügt, keine entfernt. Der Kandidat enthält 33 characters-, 12 materials-, 134 models-, 126 panorama- und 84 particles-Einträge.
- ReloadRebindsRowsAndKeepsLastGoodPages prüft über die produktive Validierung und Menüübernahme eine zusätzliche JSON-Unterseite, geänderte Reihenfolge, ungültiges Ziel, alte Klicks sowie Vor und Zurück. Ausführung mit --no-build. Die Spielerkontroller und Anzeige sind simuliert. Die Befehle wurden nicht in einer CS2-Konsole ausgeführt.

| Datei | SHA-256 jeweils vor und nach dem JSON-Test |
| --- | --- |
| 3861001356_000.vpk | C030BB510B8C38026B0DF9A6D5F7769D946412C33C0438464B3777A2CA07D0E2 |
| 3861001356_dir.vpk | BD67BC995C88EE4D5073BC6E4C95FB569BF45FBB599D2A0BBC1DABCBCE09E88F |
| Linux WCS2.dll | DCE86D28A9ADFED6366E53E6039D961EAB743E159F0EDC26D908096247EAC072 |
| WCS2.dll im Testprozess | 177AF219E57C127F8790AE23BEFFB86DA8319C467DCAD0AF3FD98173D03B0701 |

## Offene Spielabnahme und spätere Einführung

1. Einen isolierten Linux-Testserver mit CounterStrikeSharp sowie zwei vollständig neu gestartete Testclients verwenden. WSL war auf dem Build-PC nicht installiert. Keine produktive Installation für diesen Versuch verwenden. Immer nur ein Paket mit denselben Pfaden einbinden.
2. Altes Plugin mit neuem Paket, neues Plugin mit altem Paket im Modus 1 und beide neuen Komponenten im Modus 2 prüfen. Bei jeder Kombination !wcs, !wcsclose, !spendskills, !shop, !settings, !wcsadmin, wcs_hud_status, wcs_ui_status, Spielermodelle und Human Rift prüfen.
3. Das Beispiel aus Menus.md mit wcs_reload validate und wcs_reload live wiederholen. Vorher und nachher Screenshots und Prüfsummen aufnehmen. Rechte entziehen, neu verbinden, Map wechseln, Cursor nach Timeout prüfen. Lange deutsche Texte, Umlaute, Kontrast, Maus, Hover und alle fünf Ansichten bei 4:3, 16:9 und 21:9 prüfen. Zwei Spieler mit verschiedenen Sprachen und Seiten vergleichen.
4. Erst nach Freigabe die bisherige VPK sichern und das bestehende Item aktualisieren. In game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg gehört 3861001356 in mm_extra_addons, nicht zusätzlich in mm_client_extra_addons. mm_addon_mount_download auf 1 lassen. Clients neu starten und das Paket prüfen. Erst dann uiVersion auf 2 umstellen und neu laden.
5. Bei Problemen uiVersion auf 1 setzen und neu laden. Falls nötig das gesicherte Paket nach Freigabe auf demselben Item wiederherstellen und Clients neu starten. Datenbank und individuelle Konfigurationen beibehalten.
