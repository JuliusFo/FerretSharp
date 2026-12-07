# CI und Release

Aus der `CLAUDE.md` ausgelagert (Gesamt-Review 3.31.0, Teil C). Vor Änderungen an `.github/workflows/`, an der Version oder vor einem Release lesen. Entscheidungen: ADR 0002 (Versionierung), ADR 0024 (Velopack).

## Versionierung

- SemVer, Version in `Directory.Build.props`, `CHANGELOG.md` pflegen (Abschnitt `## [X.Y.Z] - Datum`).
- Mit dem CHANGELOG den Release-Stand der Pakete setzen (Entscheidung des Nutzers, Review 3.70.0, D1): Spalte „Release“ im Index `docs/work-packages/README.md` (Zeilen in Release-Reihenfolge, Paketbereich der Versionszeile), „noch ohne Release“ im Kopf jedes Protokolls. Schritt 7 der Release-Skill zählt nach dieser Spalte.
- Reihenfolge der Unterabschnitte (Entscheidung des Nutzers, 2026-10-26): `Security`, `Added`, `Changed`, `Fixed`, `Internal`. Liegt das Hauptthema eines Releases in einem anderen Abschnitt, darf dieser nach vorn (3.49.0: `Changed` vor `Added`). Kein Test, nur Regel.
- Git-Tag `vX.Y.Z` je Release. **Der Push des Tags veröffentlicht das GitHub-Release** – erst taggen, wenn der CHANGELOG-Abschnitt steht (er wird zu den Release-Notizen und zum Text im Update-Dialog der App).
- Nicht pushen und nicht taggen ohne Rückfrage beim Nutzer.

## CI (`.github/workflows/ci.yml`)

- **Linux:** Core, UI und AppTrace bauen, Unit- und Integrationstests (Oracle in Docker; .NET-8-Runtime für den ModelHost) mit Coverage (`Microsoft.Testing.Extensions.CodeCoverage`, Einstellungen `tests/coverage.config`, Bericht per ReportGenerator).
- **Hängende Tests (WP-102, Unit-Tests seit Review 3.75.0, C4):** Startet oder endet 10 min (Unit-Tests: 5 min) lang kein Test, beendet der Hang-Dump den Lauf (vor dem Timeout des Jobs); der Schritt „Hanging tests“ zeigt die laufenden Tests (`…_hang.log`), Log und Dump liegen im Artefakt `hang-dump`. Der Dump enthält den Speicher des Testprozesses und ist für jeden lesbar, der den Lauf sieht – der Linux-Job bleibt deshalb ohne Secrets. Lokal derselbe Aufruf: `dotnet test tests/FerretSharp.Integration.Tests --hangdump --hangdump-timeout 10m --hangdump-type Heap --results-directory <Ordner>`; unter 30 s schlägt er schon beim Containerstart an (rund 20 s samt Neustart der Instanz).
- **Zeilenenden:** der eigene Job `line-endings` bricht ab, wenn eine committete Textdatei nicht ihrer normalisierten Form entspricht (CRLF im Repo); beheben mit `git add --renormalize <Datei>` (ein einzelnes CR, `CR CR LF`, muss vorher in der Datei selbst raus: Git entfernt nur das CR direkt vor dem LF). Nötig wäre das nur für Dateien mit `text` bzw. `eol=` (`*.cs`, `*.xaml`, `*.md`, die Textendungen unter `pages/`, `tools/linux/*.sh`): die sind nach dem Checkout geändert und ließen den Badge-Job scheitern (`fix-line-endings.md`). Unter `text=auto` lässt Git eine Datei mit CR im Index in Ruhe, und ein einzelnes CR macht sie für Git binär – deshalb `*.md text`.
- **Coverage-Badge:** auf `main` schreibt der Job `coverage-badge` `coverage.json` in den Branch `badges` für das README-Badge. Lokal: `tools/coverage/Get-Coverage.ps1` (gleiche Messung; unter Linux liegt AppTrace ein paar Zeilen niedriger). Kindprozesse mit eigener Kopie der gemessenen DLLs gehören aus der Messung (`.claude/rules/tests.md`).
- **Lokal wie der Linux-Job:** `tools/linux/Test-Linux.ps1` kopiert den Arbeitsstand (auch Uncommittetes) in einen Container mit .NET-10-SDK und .NET-8-Runtimes, baut Core, UI und AppTrace mit `-warnaserror` und führt die Unit-Tests aus; ins Repo schreibt er nichts. Vorher prüft er wie `line-endings`, nur lesend, ob eine Textdatei im Index CRLF hat. Ohne Integrations- und JS-Tests.
- **Windows:** ganze Solution mit `-warnaserror`, Unit-Tests. Die Integrationstests laufen unter Windows nicht in der CI: Die Windows-Runner von GitHub führen nur Windows-Container aus, das Oracle-Image ist ein Linux-Image (WP-102).
- **Pflicht-Checks (Entscheidung des Nutzers, 2026-11-12):** Das Ruleset „Protect main“ verlangt für einen Merge die Jobs „Core, UI and tests (Linux)“, „Solution (Windows)“ und „Line endings“ (nicht aktuell mit `main` nötig). Repo-Admins stehen auf der Bypass-Liste: Doku-Commits gehen weiter direkt auf `main`, ein roter PR lässt sich nur mit dem ausdrücklichen „Bypass rules“ mergen. Ein umbenannter oder neuer Job muss im Ruleset mitgeändert werden, sonst wartet jeder PR auf einen Check, der nie kommt.
- **Concurrency:** Ein neuer Lauf desselben PRs bzw. von `main` bricht den älteren ab. PR-Läufe sind nach der PR-Nummer gruppiert, nicht nach `github.ref`: Ein Lauf, den GitHub für einen Push kurz vor dem Merge erst danach startet, hat den Ref `refs/pull/N/merge` nicht mehr, lief in der Gruppe von `main` und brach dort den Lauf des Merge-Commits ab (`fix-ci-concurrency.md`).

## Distribution (Velopack, ADR 0024)

- Bauen: `dotnet publish src/FerretSharp.App -c Release -r win-x64 --self-contained -o <ziel>`, dann `vpk pack` (lokales Tool in `dotnet-tools.json`, gleiche Version wie das Paket `Velopack`).
- Der self-contained Publish bricht ab, wenn das SDK eine Runtime unter `MinimumBundledRuntime` (`Directory.Build.props`) mitbringen würde – sie hätte bekannte Sicherheitslücken (R9, Entscheidung des Nutzers; `global.json` bleibt). Nach einem Sicherheits-Release der Runtime den Wert anheben; lokal hilft dann nur ein SDK-Update.
- Release über `.github/workflows/release.yml`: Tag `vX.Y.Z` → Version gegen `Directory.Build.props` prüfen, Core-Tests, bauen, vorheriges Release für die Delta-Pakete holen, packen → `FerretSharp-win-Setup.exe`, `FerretSharp-win-Portable.zip`, volle und Delta-Pakete, `releases.win.json`. Notizen aus dem CHANGELOG-Abschnitt. Für bestehende Tags per `workflow_dispatch`.
- Das einfache Zip des Ordners gab es bis 3.29.0; seit 3.30.0 nur noch die Velopack-Dateien.
- `Program.Main` ruft zuerst `VelopackApp…Run()`, dann die Instanzsperre (eine Instanz je Datenordner). Installiert prüft die App auf Updates (Einstellungen › Updates); ohne Installation (Debug, `dotnet run`, E2E) passiert nichts.
- Lokale Release-Builds landen unter `artifacts/` (nicht eingecheckt).
- **Weiterleitungsseite für Links** (ADR 0026, Nachtrag): `.github/workflows/pages.yml` veröffentlicht `pages/` auf GitHub Pages, sobald sich der Ordner auf `main` ändert (oder per `workflow_dispatch`); unabhängig von Releases. Pages muss in den Repository-Einstellungen einmal auf „GitHub Actions“ stehen.
- Updates im E2E prüfen: `docs/e2e-testing.md` › Updates (nie `Setup.exe` starten).

## Bilder im Changelog (WP-49)

Der CHANGELOG-Abschnitt erscheint an drei Stellen: im Repo, als Text des GitHub-Releases und im Update-Dialog der App. Bilder gehen überall, wenn sie so eingebunden sind:
- **Ablage:** `docs/images/changelog/<version>-<name>.png` (oder `.webp`), Dateiname nur aus Buchstaben, Ziffern, `.`, `-`, `_`.
- **Einbinden:** relativ und als eigene Zeile, `![Alt-Text](docs/images/changelog/3.34.0-dialog.png)` – unter dem Punkt, zu dem es gehört, eingerückt und **mit einer Leerzeile davor und danach**: Ohne setzt GitHub das Bild in den Absatz des Punkts, mitten in dessen Text (beim ersten Bild in 3.42.0 passiert; `ChangelogTests` prüft es). Der Dialog zeigt es so oder so als eigenen Block nach dem Punkt. Mitten in einem Satz zeigt der Dialog nur „!Alt-Text“.
- **Release-Workflow:** schreibt die Pfade beim Ausschneiden auf `https://raw.githubusercontent.com/JuliusFo/FerretSharp/vX.Y.Z/<pfad>` um (für `changes.md` und `notes.md`) und bricht ab, wenn ein Bild fehlt oder nicht direkt unter `docs/images/changelog/` liegt. Vorher schon `ChangelogTests` (Core, laufen auch im Release): eigene Zeile, Alt-Text, Ordner, Dateiname, vorhanden, höchstens 400 KB.
- **Dialog:** zeigt nur Bilder von `raw.githubusercontent.com/JuliusFo/FerretSharp/…` (`ReleaseNotes.OwnImageUri`), sonst den Alt-Text; lädt das Bild nicht (offline, VPN), steht der Alt-Text als Hinweis da. Klick öffnet das Bild im Browser. Erst Installationen ab 3.34.0 zeigen Bilder, ältere zeigen „!Alt-Text“.
- **Aufnahme:** zugeschnittene Ausschnitte statt ganzer Fenster, Ziel 100–200 KB (die Bilder liegen für immer in der Git-Historie; das Velopack-Paket wird nicht größer). **Dunkles Theme** (Entscheidung des Nutzers, 2026-10-14: eine Variante, dunkel), englische Oberfläche. Aufnahme wie die README-Screenshots (`docs/e2e-testing.md` › README-Screenshots: eigene Instanz mit `--data-dir`, Beispiel-DB, `--theme=dark --lang=en`, CDP `Page.captureScreenshot` mit `clip`), nie echte Verbindungen, Hosts oder Daten.
- **Alt-Text:** ein lesbarer Satz, was das Bild zeigt – er steht offline, in älteren Versionen und für Screenreader an seiner Stelle.
