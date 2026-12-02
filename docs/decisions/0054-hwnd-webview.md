# ADR 0054: BlazorWebView mit dem HWND-WebView2 (Scarlet-Fork) statt Microsofts Composition-Control

- Status: akzeptiert. Der Nutzer hat das Paket in Auftrag gegeben („Ja, Paket planen“, 2026-12-02) und auf Plan und offene Fragen geantwortet: „Ja, alle Vorschläge“ (2026-12-02).
- Datum: 2026-12-03
- Paket: WP-95 (`docs/work-packages/wp-95-hwnd-webview.md`), Branch `wp/95-hwnd-webview`
- Bezug: ersetzt ADR 0038 und 0039; ändert ADR 0004 (TFM, Control) und den Stack in `CLAUDE.md` §3. ADR 0043 bleibt, wirkt aber nur noch auf das, was WPF selbst zeichnet. Vorbild ist RepoBoard ADR 0020 (seit RepoBoard 1.2.0, 2026-12-01).

## Kontext

Seit .NET 10 zeigt Microsofts `BlazorWebView` für WPF die Seite über `WebView2CompositionControl`: Das Bild wird per `GraphicsCaptureSession` aufgenommen, auf der GPU in eine geteilte Textur kopiert und als `D3DImage` gezeigt. Daraus kamen in FerretSharp:
- das stehende Bild nach Ruhezustand, Sitzungswechsel und RDP;
- verlorene Bilder („steht bis zum Klick“) und das Bild der falschen Größe über RDP;
- Getipptes erst mit dem nächsten Blinken;
- Ziehen, das am Fensterrand endete;
- Render-Fehler am Dock (`UCEERR_RENDERTHREADFAILURE`);
- fortlaufende Bilder im Leerlauf unter Windows 11 23H2.

Die Umgehungen gehen per Reflection auf private Member von `GraphicsItemD3DImage` und brauchen eine gepinnte WebView2-Version. Es sind `WebViewCapture` (ADR 0038), `CopyFence` (ADR 0039), `WebViewSizeWatch`, `HoldMouseWhileDragging`, die Neustart-Haken in `App` und `MainWindow` und `dropRepeatedMouseDown` in `monaco.js`. Microsoft hat nichts davon behoben (WebView2Feedback #5566, #5653, #5792, #5814, #5816 offen). ADR 0038 verwarf das HWND-Control, weil BlazorWebView es nicht anbietet.

`Scarlet.AspNetCore.Components.WebView.Wpf` (ScarletKuro, Apache-2.0) ist ein Fork von Microsofts WPF-`BlazorWebView` und nimmt das klassische HWND-basierte `WebView2` wie bis .NET 9. Die Seite zeichnet in ein eigenes Kindfenster, ohne Aufnahme und ohne Kopie. RepoBoard nutzt ihn seit 1.2.0; dort sind Hover und Klick schneller geworden, und über RDP läuft es (Test des Nutzers).

## Entscheidung

- **Paket:** Der Fork in Version **1.3.0** ersetzt `Microsoft.AspNetCore.Components.WebView.Wpf` 10.0.120. 1.3.0 enthält gegenüber RepoBoards 1.2.2 genau einen Fix: Die IPC-Brücke bleibt bis zum Entsorgen der Komponenten offen, JS-Interop in `DisposeAsync` geht auch beim Schließen. Namespace und Assemblyname bleiben die von Microsoft: `MainWindow.xaml` und `AddWpfBlazorWebView` ändern sich nicht. Den Kern `Microsoft.AspNetCore.Components.WebView` pinnt FerretSharp selbst auf den Stand von `Components.Web` (10.0.14; der Fork referenziert 9.0.23). WebView2 steht auf der Mindestversion des Forks (1.0.4370.26).
- **Entfernt:**
  - `WebViewCapture`, `CopyFence` und `WebViewSizeWatch`;
  - `HoldMouseWhileDragging`;
  - der Neustart der Aufnahme beim Wiederherstellen aus minimiert, nach Resume und nach einem Sitzungswechsel. `App.WatchSleep` behält nur `ConnectionKeepAlive.CheckSoon`;
  - `dropRepeatedMouseDown` in `monaco.js`.
- **Bleibt:**
  - `WindowTheme`: setzt jetzt auch `DefaultBackgroundColor` des Controls und folgt damit einem Theme-Wechsel zur Laufzeit. Es löscht `WEBVIEW2_DEFAULT_BACKGROUND_COLOR`, sobald die WebView erzeugt ist, damit von FerretSharp gestartete Prozesse (Editor, ModelHost, Terminal) sie nicht erben;
  - `DisplayWatch`, `UiHangWatch`, `UiStallMonitor`, `WebViewCrashGuard`, `RenderFailureNotice`;
  - der GPU-Schalter über RDP und `--rdp-software` (ADR 0043). Die Seite rendert jetzt der WebView2-Prozess in sein Kindfenster, der Schalter wirkt nur noch auf WPF (Fensterhintergrund, Rahmen).
- **TFM `net10.0-windows`** statt `net10.0-windows10.0.19041.0`: WinRT brauchten nur `WebViewCapture` und `WebViewSizeWatch` (`Windows.Graphics`). Der Absturz mit `net10.0-windows` (ADR 0004) kam vom Composition-Control. Die Projektion (`Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll`, rund 24 MB) fällt aus jedem Paket.
- **Lizenzhinweise:** `THIRD-PARTY-NOTICES.txt` liegt neben `FerretSharp.exe`, in Build, Zip und installierter App. Der Fork ist Apache-2.0 und verlangt eine Kopie der Lizenz; FerretSharp lieferte bisher gar keine Hinweise aus, auch nicht für Serilog (Apache-2.0) und die MIT-Teile. `ThirdPartyNoticesTests` verlangt jedes ausgelieferte Paket mit Version und jede Bibliothek unter `wwwroot/lib` mit ihrer `LICENSE.txt`.
- **Airspace:** Über dem Kindfenster kann WPF nichts zeichnen. `MainWindow.xaml` enthält nur die `BlazorWebView`, alle Dialoge sind Blazor, Datei-Dialoge sind eigene Fenster (geprüft 2026-12-02). Neue WPF-Elemente über der Seite sind damit ausgeschlossen.

## Ergebnis (WP-95, Konsole, 2026-12-03)

Einzelheiten im Protokoll. Alles mit echter Windows-Eingabe (`SendInput`) in einer Testinstanz mit eigener Test-DB:
- **Hover**, 30 Läufe je Seite, gleiche Stelle und Fenstergröße (1440×900):
  - Branch: Median 14 ms, höchstens 22–23 ms;
  - `main` mit ADR 0039: Median 28–29 ms, höchstens 47–53 ms;
  - auf keiner Seite ging ein Bild verloren (`Measure-PictureDelay.ps1`).
- **Doppelklick:** ein Mouse-down je Klick, `detail` 1 → 2, `dblclick` feuert. Der Dreifachklick zählt 1 → 2 → 3. Das doppelte Mouse-down des Composition-Controls ist weg. Im Monaco markiert der Doppelklick das Wort und der Dreifachklick die Zeile, ohne `dropRepeatedMouseDown`.
- **Mittelklick:** weiterhin kein `auxclick`.
- **Ziehen** ohne `HoldMouseWhileDragging`:
  - Zellen markieren unter das Fenster hinaus und zurück: Das Grid scrollt draußen weiter, das Ziehen endet sauber;
  - Tabs umsortieren, auch über die Titelleiste.
- **Fenster:** Nach Maximieren, Wiederherstellen und Minimieren hat die Seite jeweils genau die Client-Größe.
- **Bilder:** Beim Wiederherstellen aus minimiert erschien kein Bild nur in Themenfarbe (8 Läufe, `CopyFromScreen`). Das erste Bild nach dem Start ist wie auf `main` ein einziges weißes `PrintWindow`-Bild des noch ungezeichneten Fensters, danach dunkel.
- **Sonstiges:** Rechtsklick-Menü, Speichern-Dialog (vorn, danach Klicks wie vorher), Tab-Taste und Renderer-Absturz (einmal neu geladen) funktionieren.

## Nicht geprüft

Diese Punkte prüft der Nutzer am eigenen Rechner:
- Ruhezustand, Sperren und Entsperren, RDP trennen und verbinden;
- Dock bzw. Monitorwechsel und DPI;
- Tippen mit echter Tastatur im großen Fenster (ADR 0039) und AltGr (`ui-grid.md`);
- Alt+Tab;
- ein Update mit gepackter Testversion.

## Folgen und Risiken

- **Verhalten außer dem Zeichnen** (Dekompilat von 1.3.0 gegen Microsofts 10.0.120, Code-Review WP-95):
  - Der `WpfDispatcher` des Forks wirft jede Ausnahme aus `InvokeAsync` zusätzlich per `BeginInvoke` auf dem WPF-Dispatcher neu, wie vor .NET 10 (Microsofts 10.0.120 legt sie nur in die Task). Darauf baut die Regel „ein Abbruch nie aus `Fire`“ (`.claude/rules/ui.md`): Mit dem Fork führt eine durchgelassene Ausnahme zum Dialog „Unerwarteter Fehler“, mit Microsofts aktuellem Paket nur ins Log.
  - `SendMessage` liest `CoreWebView2` außerhalb seines `try` und fängt nur `ObjectDisposedException` (Microsoft: `InvalidOperationException`). Nach dem Ende des Browser-Prozesses wirft so jedes Rendern; `DeadWebViewErrors` schluckt diese Fehler, solange `WebViewCrashGuard.BrowserGone` gilt.
  - `NavigateCore` und das Ändern der Root-Komponenten beobachten ihre Tasks nicht mehr selbst: Fehler dort landen nur als „Unobserved task exception“ im Log.
  - `HostPageLocator` sucht die Host-Seite zusätzlich im Ordner der exe.
  - Beim Heben des Forks oder bei einem Rückweg zu Microsofts Paket diese Punkte erneut prüfen (Prüfliste im Protokoll).
- **Ein Maintainer.** Der Fork muss jeder .NET-Version von `BlazorWebView` folgen. Bleibt er stehen, ist der Rückweg ein Revert dieses Pakets; die Umgehungen bleiben in der Git-Historie. Beim Heben des Forks seine Release-Notizen lesen und die Prüfliste aus WP-95 abarbeiten; RepoBoard mit heben (gleiche Versionen).
- **Airspace auch für Werkzeuge:** `PrintWindow` (`PW_RENDERFULLCONTENT`) zeigt das Fenster mit dem Kindfenster. CDP `Page.captureScreenshot` zeigt nur die Seite. Für „was sieht der Nutzer“ zählt eine Bildschirmaufnahme mit dem Fenster vorn (`docs/e2e-testing.md`).
- **Leeres erstes Bild:** In RepoBoard erscheint beim Zeigen aus dem Infobereich ein Bild in Themenfarbe, weil WebView2 die Seite beim Verstecken des Fensters auf `hidden` setzt. FerretSharp versteckt sein Fenster nicht; falls es doch auftritt (etwa nach dem Sperren), gilt dieselbe bekannte Grenze (Entscheidung des Nutzers, 2026-12-02).

## Verworfen

- Bei Microsofts Paket bleiben und auf Fixes warten: kein Termin, die Issues sind seit Monaten offen.
- Fork 1.2.2 wie RepoBoard: 1.3.0 behebt die IPC-Brücke beim Entsorgen, die FerretSharp mit vielen JS-Modulen trifft. RepoBoard zieht separat nach.
