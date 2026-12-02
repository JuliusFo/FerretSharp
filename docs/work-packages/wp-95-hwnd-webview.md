# WP-95 WebView ohne Aufnahme (HWND-WebView2 aus dem Scarlet-Fork)

Branch `wp/95-hwnd-webview` (von `main`), 2026-12-02/03. ADR 0054 (ersetzt ADR 0038 und 0039). Vorbild: RepoBoard ADR 0020, Protokoll `wp-26-hwnd-webview.md` im RepoBoard-Repo (seit RepoBoard 1.2.0).

## Planung
Auftrag des Nutzers: „Ja, Paket planen“ (2026-12-02), nach dem Vergleich mit RepoBoard. Plan bis dahin in `docs/roadmap.md`, mit dem Paket hierher verschoben.
- **Ausgangslage:** Microsofts `BlazorWebView` (10.0.120) zeigt die Seite über `WebView2CompositionControl`, also über Aufnahme, geteilte Textur und `D3DImage`. Davon kamen die Umgehungen `WebViewCapture` und `CopyFence` (ADR 0038/0039, private Member per Reflection, WebView2 auf 1.0.4258.31 gepinnt), `WebViewSizeWatch`, `HoldMouseWhileDragging`, die Neustart-Haken in `MainWindow` und `App.WatchSleep` und `dropRepeatedMouseDown` in `monaco.js`. Offen im Backlog: Render-Fehler am Dock, das RDP-Bild eine Größe hinterher, Bilder im Leerlauf.
- **Airspace geprüft (2026-12-02):** `MainWindow.xaml` enthält nur die `BlazorWebView`; in `FerretSharp.App` keine `Popup`s, Adorner oder transparenten Overlay-Fenster. Dialoge sind Blazor, Datei-Dialoge eigene Fenster.
- **Entschieden (Nutzer, 2026-12-02, „Ja, alle Vorschläge“):**
  - Fork in **1.3.0** (nicht 1.2.2 wie RepoBoard): behebt die IPC-Brücke beim Entsorgen. RepoBoard zieht separat nach.
  - **`THIRD-PARTY-NOTICES.txt`** in diesem Paket, mit Test, einschließlich der Bibliotheken unter `wwwroot/lib`.
  - **`WebViewSizeWatch` ganz entfernen**; `DisplayWatch` loggt die Anzeigewechsel weiter.
  - **Leeres erstes Bild** (Seite nach `Hide` auf `hidden`): falls es auftritt, gilt dieselbe bekannte Grenze wie in RepoBoard.
  - **TFM `net10.0-windows`** über ADR 0054.

## Gebaut
- **Pakete** (`Directory.Packages.props`): `Scarlet.AspNetCore.Components.WebView.Wpf` 1.3.0 statt `Microsoft.AspNetCore.Components.WebView.Wpf` 10.0.120; `Microsoft.AspNetCore.Components.WebView` selbst auf 10.0.14 gepinnt (der Fork referenziert 9.0.23); `Microsoft.Web.WebView2` 1.0.4370.26 (Mindestversion des Forks, darunter NU1109). Namespace und Assemblyname bleiben die von Microsoft: `MainWindow.xaml` und `AddWpfBlazorWebView` unverändert.
- **Entfernt:** `WebViewCapture`, `CopyFence`, `WebViewSizeWatch`, `HoldMouseWhileDragging`, der Neustart der Aufnahme beim Wiederherstellen aus minimiert, nach Resume und nach einem Sitzungswechsel. `App.WatchSleep` loggt nur noch den Energiezustand und ruft nach Resume `ConnectionKeepAlive.CheckSoon`. In `monaco.js` fällt `dropRepeatedMouseDown`.
- **`WindowTheme`:** hält das `WebView2`-Control, setzt `DefaultBackgroundColor` (folgt damit auch einem Theme-Wechsel zur Laufzeit) und `Profile.PreferredColorScheme`, gekapselt in `try` (entsorgt oder abgestürzt → Warnung im Log). Die Umgebungsvariable `WEBVIEW2_DEFAULT_BACKGROUND_COLOR` wird nach dem Erzeugen gelöscht, damit gestartete Prozesse sie nicht erben.
- **TFM** `net10.0-windows` statt `net10.0-windows10.0.19041.0`: die WinRT-Projektion (rund 24 MB) fällt aus dem Paket.
- **`THIRD-PARTY-NOTICES.txt`** im Repo-Wurzelordner, per csproj neben `FerretSharp.exe` (Build, Publish, Zip, installierte App): alle ausgelieferten Pakete mit Version und Lizenz, dazu AG Grid, Monaco (mit Verweis auf seine `ThirdPartyNotices.txt`) und Lucide; Volltexte der Lizenzen am Ende. `ThirdPartyNoticesTests` verlangt jedes ausgelieferte Paket aus `Directory.Packages.props` (ohne `Label="Tests"`) mit Version und jede Bibliothek unter `wwwroot/lib` mit eigener `LICENSE.txt`. README › License verweist darauf.
- **E2E-Werkzeuge aus RepoBoard:** `tools/e2e/Measure-PictureDelay.ps1` (Hover/Klick bis zum geänderten Fensterbild, `-Selector` Pflicht) und die erweiterte `Invoke-RealClick.ps1` (`-GapMs`, `-ViaX/-ViaY`, `-Shift`, `-Key`).
- **Doku:** ADR 0054; ADR 0038/0039 „ersetzt durch 0054“, ADR 0004 (TFM) und 0043 (wirkt nur noch auf WPF) mit Hinweis; `CLAUDE.md` §3/§4; `.claude/rules/app-host.md` (Kindfenster, Airspace, Prüfliste beim Heben), `ui.md` (Doppelklick, Ziehen aus dem Fenster, `auxclick`), `ui-monaco.md`, `ui-grid.md` (AltGr noch nicht nachgeprüft); `docs/e2e-testing.md` und `tools/e2e/README.md`; Backlog-Einträge zur Aufnahme.

## Geprüft (E2E, 2026-12-03)
Testinstanz mit `--data-dir` im Scratchpad und eigenem Test-DB-Container `ferret-wp95`; Mausaktionen mit echter Windows-Eingabe (`SendInput`, `Test-InjectedInput.ps1` vorher grün), Zustand per CDP. Vergleich mit einem Build von `main` (ADR 0039).
- **Hover** (`Measure-PictureDelay.ps1`, 30 Läufe je Seite, 1440×900, gleiche Stelle): Branch Median 14 ms, höchstens 22–23 ms; `main` Median 28–29 ms, höchstens 47–53 ms. Kein verlorenes Bild auf beiden Seiten.
- **Doppelklick:** ein `mousedown` je Klick, `detail` 1 → 2, `dblclick` feuert; Dreifachklick 1 → 2 → 3. Das doppelte Mouse-down des Composition-Controls ist weg. Monaco: Doppelklick markiert das Wort, Dreifachklick die Zeile, ohne `dropRepeatedMouseDown`.
- **Mittelklick:** weiterhin kein `auxclick` (Regel in `ui.md` bleibt).
- **Ziehen ohne `HoldMouseWhileDragging`:** Zellen markieren unter das Fenster hinaus und zurück (Grid scrollt draußen weiter, Ende sauber); Tabs umsortieren, auch über die Titelleiste.
- **Fenster:** nach Maximieren, Wiederherstellen und Minimieren hat die Seite genau die Client-Größe. Wiederherstellen aus minimiert: kein Bild nur in Themenfarbe (8 Läufe, `CopyFromScreen`). Start: das erste `PrintWindow`-Bild ist wie auf `main` das noch ungezeichnete Fenster (weiß), danach dunkel.
- **Sonstiges:** Rechtsklick-Menü, Speichern-Dialog (vorn, danach Klicks wie vorher), Tab-Taste, Renderer-Absturz per CDP (`WebViewCrashGuard` lädt einmal neu).
- `dotnet publish --no-self-contained`: `THIRD-PARTY-NOTICES.txt` neben der exe, die `LICENSE.txt` der Bibliotheken unter `wwwroot/_content/FerretSharp.UI/lib`, keine WinRT-Projektion mehr.

## Nicht geprüft (prüft der Nutzer)
- Ruhezustand, Sperren und Entsperren, RDP trennen und verbinden.
- Dock bzw. Monitorwechsel und DPI.
- Tippen mit echter Tastatur im großen Fenster (ADR 0039) und AltGr (`ui-grid.md`).
- Alt+Tab.
- Ein Update mit gepackter Testversion (Velopack).

## Prüfliste beim Heben von Fork oder WebView2
Release-Notizen des Forks lesen, dann in einer Testinstanz mit echter Eingabe: Start hell und dunkel; Maximieren, Wiederherstellen, Minimieren (Viewport = Client-Größe); Hover und Klick mit `Measure-PictureDelay.ps1` gegen den Stand davor; Doppel- und Dreifachklick (Grid, Monaco); Ziehen über den Fensterrand (Zellen, Tabs); Kontextmenü, Datei-Dialog, Renderer-Absturz und Ende des Browser-Prozesses (`msedgewebview2` ohne `--type` beenden: nur die Frage nach dem Neustart, keine Fehlerdialoge); ein Abbruch in per `Fire` gestarteter Arbeit bleibt still. Das Verhalten des Forks außer dem Zeichnen (ADR 0054, „Folgen und Risiken“) im Dekompilat gegen die vorige Version vergleichen. RepoBoard mit heben (gleiche Versionen).

## Gefunden, nicht Teil des Pakets (Backlog)
- Nach einem Neuladen durch `WebViewCrashGuard` öffnet sich kein Tab mehr („+ SQL“, Doppelklick auf eine Tabelle); auf `main` genauso.
- TraceEvent liefert seine nativen Helfer für amd64, arm64 und x86 aus, gebaut wird nur win-x64.
