# Tiefen-Review Verbindung: Fenster und Beenden 3.83.0 (2026-12-22)

Auftrag des Nutzers (2026-12-22): `/deep-review` mit „Was als nächstes?“, dann zu Grenzen, Invarianten und Blickwinkeln „Passt so, starten“. Der Ablauf wurde noch nie vollständig gelesen; er ist die zweite Hälfte von „Verbindung“, die Sessions kamen am selben Tag dran (`review-3.83.0-connection-sessions.md`).

Zuerst entstand eine **Landkarte** (Anhang): 30 Eintrittspunkte, rund 9.000 Zeilen, die jeder Agent lesen konnte, dazu etwa 1.000 Zeilen aus größeren Dateien. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `ed1263e6` (3.83.0 plus Unreleased mit WP-119 und R13):
- **WL** – Lebensdauer und Ressourcen
- **WS** – Zustand und Wettläufe
- **WG** – Zugehörigkeit, Schutz, Sicherheit
- **WT** – Tests, mit einer Mutations-Stichprobe in einer eigenen Kopie

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgestellt** = ein Test, der nur für das Review existiert, zeigt das falsche Verhalten (rot auf dem heutigen Code; liegt für R14 im Scratchpad). **Gemessen** = mit einer kleinen WPF-App, die nur dafür gebaut wurde. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten.

**Stand:** Entscheidungen des Nutzers am Ende; umgesetzt als R14 (Branch `wp/r14-review-connection-windows`, Protokoll `docs/work-packages/r14-review-connection-windows.md`, Release 3.84.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-22) | Ergebnis |
|---|---|---|
| 1 | Nicht committete Arbeit verschwindet nie still | hält nicht: **A1, A2, A3**, A4–A9; Rand A20, A25. Ein Tab, ein Satellit und ein Nebenfenster fragen richtig, außer nach dem LOB-Editor (A7) |
| 2 | Eine Verbindung in genau einem Fenster, ein Tab an genau einer Stelle; Aktion, Dialog und Hinweis erreichen die gemeinte Verbindung | Zuordnung und Umzug halten; einzelne Wege nicht: A8, A13–A15, A17, A18, A20, A24, A26 |
| 3 | Der Schutz wird unterwegs nie gelockert | hält: Freischaltung, Umzug, Neuladen, Neuverbinden, Haken „Produktion“. Der Nutzer sieht aber nicht immer, dass er auf Prod committet (A16); mit einer doppelten Workspace-Id schreibt ein Tab in die falsche Verbindung (A18) |

## Ohne Befund geprüft (Auszug)

- **Hub und Fenster:** `OpenIn`, `Move`, `CloseWindow` und `Leave` halten genau einen Besitzer; ein geschlossenes Fenster nimmt keinen Umzug an. Verschachtelte `Changed` sind harmlos, jeder Handler liest den Zustand neu. Ein Umzug zu einem Fenster, das erst startet, wird nachgeholt.
- **Satelliten:** Ein Tab steht nie zugleich in der Leiste und im eigenen Fenster; Warten, Wiederkehren und Ende treffen den richtigen Tab, auch wenn die gespeicherte Liste sich ändert. Zurückgeben fragt nach getippten Werten.
- **Trennen:** Speichern, Vergessen und Abräumen laufen ohne `await` dazwischen; alle Verbindungen einer Gruppe verlassen `Open` zugleich. Schließen neben Wiederöffnen überschreibt keine Workspace-Datei (Rand: eine gesperrte Datei, sehr selten).
- **Freischalten:** nur im Speicher am Scope. Überlebt Umzug, Satellit und Neuladen, endet mit Sperren, Schließen, Trennen und Neuverbinden.
- **Haken „Produktion“:** wirkt sofort, auch beim Verbinden, in anderen Fenstern und in Satelliten. Nirgends `Kind == Prod`.
- **Commit auf Prod** über den normalen Dialog: genau die gezeigte Liste, auch nach Schreibproblem und Schlüsselfrage.
- **Lebensdauer:** An- und Abmelden der Ereignisse paarweise in beiden Shells und im Controller; Waisen-Seiten bedienen nichts; `windows.json` wird vor dem Schließen der Nebenfenster und in der richtigen Reihenfolge geschrieben.
- **Sicherheit, Quelle bis Senke:** Links (Startargument, Pipe) nur nach Bestätigung und mit gebundenen Werten; der Neustart nimmt nur eigene Argumente; `UrlLoading` öffnet nur `https`; `windows.json` von Hand ist begrenzt; Agenten-Anfragen gehen ans Fenster der Verbindung und werden auf Prod abgelehnt; Logzeilen einer Prod-Verbindung tragen nur Codes. Lücken: A18, A19, A31.

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, `App/` = `src/FerretSharp.App/`, `WL` = `UI/State/Workspaces/WorkspaceLifecycle`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | WS1 | `WL.cs:462-486`, `:527-531`, `UI/Components/Shell/LeaveDialog.razor:24` | **„Abbrechen“ im Verlassen-Dialog bricht nicht ab.** `LeaveAsync` hält die Frage in einer lokalen Variablen und prüft nach dem Commit nicht, ob sie noch gilt.<br>Ablauf: Fenster schließen, „Commit“, der Commit hängt über das VPN. Der Nutzer klickt „Abbrechen“ und arbeitet weiter. Kommt der Commit zurück, committet die App auch den nächsten Workspace und **beendet sich ohne weitere Frage** (bzw. trennt). Was seitdem entstand, ist weg.<br>Dazu löscht ihr Ende jede andere Frage, die inzwischen offen ist.<br>Vorschlag: nach jedem Schritt prüfen, ob die eigene Frage noch steht; sonst enden, ohne nächsten Workspace und ohne Fortsetzung. | **nachgestellt** (drei Tests: trennt, committet den zweiten und beendet, löscht die andere Frage) |
| A2 | WS2, WG | `WL.cs:445-459, 485`, `WL.Connections.cs:265-270`, `App/Views/ShellHostWindow.xaml.cs:127, 154-158` | **Die Antwort gilt für den Stand der Frage.** Der Dialog sperrt nur sein Fenster; andere Fenster und Tab-Fenster bleiben bedienbar.<br>Ablauf: Beenden fragt nach Workspace A. Im zweiten Fenster entsteht Arbeit in B. „Commit“ committet A und beendet, B ist weg, ohne genannt worden zu sein. Ebenso beim Trennen mit einem Tab-Fenster eines anderen Workspaces.<br>Vorschlag: nach der Antwort noch einmal durch dieselbe Prüfung, bis nichts mehr offen ist. | **nachgestellt** |
| A3 | WL1, WS6 | `App/App.xaml.cs:71`, `App/Views/ShellHostWindow.xaml.cs:119-153`, `App/Services/WindowHost.cs:62-68` | **Abmelden, Herunterfahren und ein Neustart durch Windows Update verwerfen alles ohne Frage.** `SessionEnding` schreibt nur ins Log. WPF schließt danach jedes Fenster und ignoriert das „Nein“ im `Closing`; die Frage geht in ein Fenster, das gerade verschwindet. Transaktionen rollt Oracle zurück, Ausstehendes ist weg, nach dem Start sagt es niemand. Auch die Fensterplätze werden dann nicht gespeichert.<br>Vorschlag (Frage 1): bei offener Arbeit das Ende ablehnen (Windows nennt FerretSharp dann als Grund), das Hauptfenster holen und fragen; bei einem erzwungenen Ende beim nächsten Start sagen, was verloren ging. | WPF-Verhalten **gemessen** (`WM_QUERYENDSESSION`: Fenster schließt trotz `Cancel`; mit Ablehnung in `SessionEnding` läuft die App weiter); der Weg in der App nachgeprüft |

### Mittel – Arbeit geht verloren

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A4 | WS3, WL4 | `WL.Connections.cs:223, 264-270`, `WL.cs:494` | **Beenden verwirft die Arbeit einer verlorenen Verbindung ohne ein Wort** (Backlog aus R13, bestätigt). VPN weg, 30 Zellen ausstehend, Alt+F4: zu. „Trennen“ und „Neu verbinden“ fragen seit R13. Ein Commit mit offenem Ausgang wird auch nicht genannt.<br>Vorschlag: dieselbe Frage wie beim Trennen; der Test, der das heutige Verhalten festhält, wird umgedreht. | **nachgestellt** |
| A5 | WL4, WS4 | `WL.cs:442-459`, `WL.Connections.cs:223`; Gegenstück `UI/State/Workspaces/LostWork.cs` | **Tabellen-Entwürfe und getippte Formularwerte einer gesunden Verbindung zählen nicht.** Neue Tabelle mit 20 Spalten entworfen, dann „Trennen“, „Alle trennen“, Workspace schließen, Löschen, „Neu verbinden“ nach geänderten Einstellungen oder Beenden: weg, ohne Frage. Schließen des Tabs fragt danach, Trennen einer *verlorenen* Verbindung auch.<br>Vorschlag: B1. | **nachgestellt** (Entwurf beim Beenden, Trennen, Workspace); Formularwert nachgeprüft – der Nachstell-Test dafür war fehlerhaft (R14) |
| A6 | WS7 | `WL.cs:447`, `WL.Connections.cs:223`, `UI/Shell.razor:367`, `UI/State/Workspaces/StatementRunner.cs:300-346` | **Laufendes DDL aus Editor oder Designer hält nichts auf.** Der Designer führt sechs `ALTER TABLE` aus, beim dritten schließt der Nutzer das Fenster: sofort zu, die Tabelle ist halb umgebaut. Für Rollout und Vergleich hat R10 genau das verhindert.<br>Vorschlag: Beenden, Trennen und Schließen zählen auch laufende Arbeit; der Dialog zeigt sie wie einen laufenden Commit. | **nachgestellt** (Beenden, Trennen) |
| A7 | WS5, WL4 | `UI/State/Shell/ShellActions.cs:124-126`, `App/Views/ShellHostWindow.xaml.cs:119-153`, `UI/Components/Grid/LobEditorDialog.razor`, `UI/State/Connections/AutoReconnect.cs:232` | **Zelleingabe und LOB-Editor gehen auf mehreren Wegen verloren.**<br>• „In neuem Fenster öffnen“ per Taste verschiebt trotz offener Zelle (Backlog-Verdacht bestätigt).<br>• Das Hauptfenster fragt beim Schließen nicht nach einer offenen Zelle; Nebenfenster und Tab-Fenster tun es.<br>• Der LOB-Editor meldet geänderten Text nirgends: Nebenfenster oder Tab-Fenster schließen, trennen, beenden, und ein langer CLOB-Text ist weg.<br>• Automatisches Neuverbinden sieht weder Zelle noch LOB-Editor.<br>Vorschlag: überall dieselbe Frage wie beim Nebenfenster; der LOB-Dialog meldet sich wie das Formular. | Taste **nachgestellt**, übrige nachgeprüft; ob Chromium die Zelle beim Fokusverlust vorher meldet, ist offen |
| A8 | WG3 | `UI/State/Workspaces/WorkspaceEditing.cs:862-919` | **Commit und Rollback aus einem anderen Fenster übergehen dessen Formulare und laden dessen Tabs nicht neu.** `WorkspaceEditing` arbeitet immer am eigenen `ShellState`.<br>• Fenster 2: ein Wert im Formular getippt. Hauptfenster schließen, „Commit“: Der Wert fehlt, auch ein ungültiger hält nichts auf.<br>• Scheitert nach einem gelungenen Rollback ein anderer Workspace, bleibt die App offen und Fenster 2 zeigt weiter die zurückgerollten Werte.<br>Betrifft Beenden, Trennen über den Umschalter, Gruppe, Löschen.<br>Vorschlag: eine Stelle, die den `ShellState` des Fensters der Verbindung nimmt (wie `WorkspaceLifecycle.ShellOf`). | **nachgestellt** (beide Teile) |
| A9 | WL3, WG15, WT3 | `UI/State/Shell/ShellController.cs:405-410`, `App/Views/ShellHostWindow.xaml.cs:127` | **Lädt die Hauptseite nach einem Absturz neu, schließt ✕ solange ohne Frage.** Die alte Shell setzt `CanExit` auf null, und null heißt „darf schließen“. Die Lücke dauert, bis alle Tabs abgebaut sind; über ein stilles VPN vermutlich Sekunden, das Fenster ist dabei weiß.<br>Vorschlag: Der Host fragt ohne Shell nativ, wenn es offene Arbeit gibt; die alte Shell räumt nur ab, was von ihr stammt. | **nachgestellt** (Zustand); die Dauer ist Verdacht |
| A10 | WL2, WS8, WG9 | `UI/State/Shell/CrashReload.cs:53-60`, `App/Services/WebViewCrashGuard.cs:129-153` | **„Verwerfen und neu laden“ nach einem Absturz verwirft nichts.** Seit WP-112 liegen die Änderungen nicht mehr in der Seite. Sie stehen danach wieder als ausstehend da, und der nächste Commit schreibt, was der Nutzer verworfen hat. Der Text „ginge beim Neuladen verloren“ stimmt auch nicht mehr.<br>Vorschlag (Frage 2): immer ohne Frage neu laden. Das beantwortet den Backlog-Punkt „Frage vor dem Neuladen noch nötig?“. | **nachgestellt** im Zustand; das echte Neuladen braucht einen E2E |
| A11 | WS9 | `App/Services/WebViewCrashGuard.cs:192-216, 122-141` | **Seite abgestürzt und VPN still: Die App lässt sich nicht mehr beenden.** Die native Frage wartet ohne Grenze auf Commit oder Rollback; jedes weitere ✕ schreibt nur ins Log. „Session trennen“ gibt es nur in der toten Seite.<br>Vorschlag (Frage 4): nach 15 s nativ anbieten, die Sessions aufzugeben und zu beenden. „Zurückrollen“ geht gar nicht über die Leitung – Schließen rollt zurück. | nachgeprüft |
| A12 | WL5 | `App/Services/WebViewCrashGuard.cs:95-97, 122-127` | **Stürzt eine zweite Seite ab, während die native Frage offen ist, bleibt sie weiß.** Ihr Neuladen wird übersprungen und nie nachgeholt.<br>Vorschlag: vormerken und danach neu laden. Mit A10 bleibt nur der Fall „nativer Commit läuft“. | nachgeprüft |

### Mittel – falsches Fenster, falsche Verbindung

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A13 | WG1, WT1 | `UI/Components/Shell/ConnectionLostBanner.razor:35`, `WL.Connections.cs:190` | **„Trennen“ im Banner eines Tab-Fensters trennt die falsche Verbindung.** Der Knopf nimmt die im Hauptfenster gezeigte statt der verlorenen: Hat die gezeigte keine offene Arbeit, geht sie sofort und ohne Frage zu.<br>Vorschlag: die Verbindung des Banners übergeben, die Überladung ohne Angabe entfernen. | **nachgestellt** (zwei Tests) |
| A14 | WG5, WS10, WT2 | `WL.Connections.cs:174-187`, `UI/State/Connections/ConnectionHub.cs:294-324` | **„Neu verbinden“ nach geänderten Einstellungen holt die Verbindung ins falsche Fenster.** Prod ist in Fenster 2 offen, bearbeitet wird sie im Hauptfenster: Danach steht sie dort, auch für den nächsten Start gemerkt.<br>Schließt der Nutzer Fenster 2, während die alten Sessions noch schließen, landet sie sogar in dem **geschlossenen** Fenster: offen, aber nirgends zu sehen.<br>Vorschlag: das Fenster vorher merken und dort verbinden; in ein geschlossenes öffnet der Hub nie, sondern ins Hauptfenster. | **nachgestellt** (beide Teile) |
| A15 | WG7, WG8 | `WL.cs:180-188`, `WL.Windows.cs:101-112`, `UI/State/Shell/ShellState.cs:380-385` | **Fragen bleiben im falschen Fenster hängen.**<br>• „Freischalten“ im Rollout-Dialog für eine Verbindung eines anderen Fensters: Das Fenster kommt nach vorn, die Frage erscheint nirgends.<br>• Eine offene Frage (Commit, Rollback, Tab schließen, Agenten-Vorschlag) hält das Verschieben nicht auf, obwohl ADR 0065 das sagt.<br>• Die Freischalt-Frage taucht später ungefragt wieder auf, wenn die Verbindung wieder gezeigt wird.<br>Vorschlag: Freischalten ans Fenster der Verbindung geben; `Refusal` kennt alle offenen Fragen; ein Wechsel der Anzeige beendet die Freischalt-Frage. | **nachgestellt** (drei Tests) |
| A16 | WG2, WG12 | `UI/Components/Shell/LeaveDialog.razor`, `UI/State/Connections/ConnectionLabel.cs:35-36`, `UI/Components/Shell/DialogHost.razor:84-95`, `App/Services/WebViewCrashGuard.cs:209-219` | **Beim Verlassen committet man auf Prod, ohne es zu sehen.** Betrifft die Frage nur eine Verbindung, nennt sie nur „Workspace 1 – 3 geschrieben“: keine Verbindung, kein Prod, keine Liste, der normale Knopf. Beim Beenden kann das eine Verbindung eines anderen Fensters sein. Die native Frage nach einem Absturz nennt gar nichts. Rollback und „Session trennen“ nennen die Verbindung auch nicht.<br>Vorschlag (Frage 3): immer die Verbindung nennen; bei Prod Kennzeichen, Liste der Schreibvorgänge und roter Knopf wie beim normalen Commit. | **nachgestellt** (Verlassen, Rollback); nativ nachgeprüft |
| A17 | WG6, WL6, WS11 | `UI/State/Shell/ShellController.cs:178`, `UI/Shell.razor:441-447`, `App/Services/RunningInstance.cs:26-38`, `UI/Components/Common/ModalFrame.razor:68-75` | **Fragen des Hauptfensters bleiben hinter anderen Fenstern.**<br>• „Jetzt neu starten“ (Update) in Fenster 2: Die Frage nach offener Arbeit steht unsichtbar im Hauptfenster, es sieht aus, als passiere nichts.<br>• Ein Link aus dem Browser holt das vorderste Fenster statt des Hauptfensters; der Dialog steht dahinter. Ebenso ein zweiter Start.<br>Vorschlag: Wer im Hauptfenster fragt, holt es nach vorn; der zweite Start bittet die laufende Instanz darum. | Beenden **nachgestellt**; `MainWindowHandle` **gemessen** (das vorderste Fenster) |
| A18 | WG4 | `Core/Workspaces/WorkspaceStore.cs:39-53`, `UI/State/Connections/ConnectionHub.cs:262-268`, `UI/State/Workspaces/StatementRunner.cs:94-249` | **Eine von Hand kopierte Workspace-Datei leitet Schreiben in die andere Datenbank.** Steht dieselbe Workspace-Id bei zwei Verbindungen, *liest* der Tab von seiner, *schreibt* aber in die zuerst geöffnete; auch Freischalten und die Prod-Rückfrage treffen die andere. Braucht eine kopierte Datei mit geänderter Verbindung und vergessener Id.<br>Vorschlag: nur Dateien laden, deren Name zur Id passt, die anderen melden; Schreiben findet die Verbindung über den Tab, nicht über die Id allein. | **nachgestellt** (Zuordnung und Laden) |
| A19 | WG10 | `Core/Connections/ConnectionStore.cs:55-66, 108` | **`connections.json` mit zweimal derselben Id lädt ohne Meldung,** und ein Klick auf die eine Verbindung öffnet die andere. Titel, Rahmen und Schutz zeigen die wirklich geöffnete.<br>Vorschlag: beim Laden ablehnen, wie bei Vorlagen. | **nachgestellt** (Laden), Klick nachgeprüft |

### Klein

| # | IDs | Befund |
|---|---|---|
| A20 | WS13 | `WL.Connections.cs:203-216, 301-315`: Die Antwort auf „Trennen“ prüft nicht, ob es noch dieselbe Verbindung ist. Wurde sie inzwischen in einem anderen Fenster getrennt und neu geöffnet, rollt sie deren neue Arbeit zurück. Ebenso löscht „Löschen“ Profil und Workspaces einer Verbindung, die während des Schließens wieder geöffnet wurde. → Nach der Antwort bzw. dem Schließen prüfen. **Nachgestellt** (beide). |
| A21 | WS12 | `ShellController.cs:376-377`, `ShellState.Pending.cs:55-57`: Bricht der Nutzer das Verbinden ab, wartet ein Link oder SQL-Skript weiter und öffnet beim nächsten Verbinden von selbst. → Bei Abbruch verwerfen, wie bei einem Fehler. **Nachgestellt.** |
| A22 | WS14 | `WL.cs:477`, `WorkspaceEditing.cs:547-552`: „Verwerfen“ hängt, „Session trennen“ stellt genau das Gewünschte her, der Vorgang endet trotzdem. Bei mehreren Workspaces auf stiller Strecke je eine Runde. → Danach weitermachen. Nachgeprüft. |
| A23 | WS15 | `WL.Connections.cs:317-322`: Trennen wechselt erst nach dem Schließen der Sessions auf die Verbindungsseite, bei stillem VPN Sekunden später, und holt den Nutzer aus den Einstellungen. → Vor dem Warten wechseln. **Nachgestellt.** |
| A24 | WS16, WL8 | `ShellWindow.cs:136-145`, `WindowHost.cs:95-111, 195-220`: Lässt sich ein natives Fenster nicht öffnen, geht der Auftrag (Verbinden, Link, Verschieben) still verloren; das halb erzeugte Fenster wird nicht geschlossen. → Auftrag ans Hauptfenster und melden. **Nachgestellt** (Verbinden). |
| A25 | WS17 | `Shell.razor:606-612`: „Tabs schließen“ nach einem Fehler der Leiste trifft den Workspace, der bei der Antwort aktiv ist, nicht den gefragten. → Workspace festhalten. Nachgeprüft. |
| A26 | WL7 | `ShellController.cs:160`, `WL.Schema.cs:139`: Was ein Neuladen der Seite überlebt (Schema-Prüfung, Neuladen nach Commit), meldet an die tote Seite; ein automatisches Neuverbinden in der Pause endet still. → Den Controller vergleichen, nicht das Fenster. **Nachgestellt** (erster Teil). |
| A27 | WL9 | `Shell.razor:381-407`, `ConnectionManager.cs:50-71`: Ein Neuladen der Hauptseite liest die App-Dateien neu; ist `connections.json` in dem Moment gesperrt, sind alle Fenster ohne Verbindungen. → Nur lesen, wenn noch nicht gelesen. Nachgeprüft. |
| A28 | WL10 | `WebViewCrashGuard.cs:90-112`: Endet der Browser-Prozess, kommt die Neustart-Frage je Fenster einmal. → Nur beim ersten Mal. Nachgeprüft im Code; ob WebView2 es je Fenster meldet, offen. |
| A29 | WL11 | `ConnectionHub.cs:426-431`, `WorkspaceSaver.cs:66-110`: Wer im selben Augenblick einen Workspace anlegt oder schließt und beendet, lässt das Ende 5 s am Speichern hängen; dessen letzter Stand fehlt. → Abseits des UI-Threads speichern. Verdacht. |
| A30 | WG11 | `WL.Connections.cs:18-55` und sieben Aufrufer (`TableMenuBody`, `AddColumnsMenuItems`, `AppStatementsPage`, `SchemaComparePage`, `SchemaDdlDialog`, `PasswordDialog`): Verbinden aus einer Seite oder einem Menü übergeht das gemerkte Fenster und löscht es. → Weiterleitung in `ConnectAsync`. **Nachgestellt.** |
| A31 | WG13 | `ConnectionProfileValidator.cs:27`, `OracleIdentifier.cs:66`: Namen importierter Verbindungen und Tabellennamen in Links behalten Steuer- und Richtungszeichen; ein Name kann in Titel und Rückfragen anders aussehen, als er ist. Der Schutz hängt nicht am Namen. → Wie bei Umgebungen bereinigen bzw. ablehnen. Nachgeprüft; die Darstellung ist Verdacht. |
| A32 | WG14 | `ConnectionHub.cs:42-55`: Als Dev geöffnet, als Prod gespeichert, Neuverbinden abgebrochen: Die Verbindung gilt wieder als Dev, bis sie verbindet. → Das gespeicherte Profil nachziehen. **Nachgestellt.** |
| A33 | WL | `Shell.razor:242`, `RolloutDialog.razor:21`: Der Rollout-Dialog öffnet in **jedem** Fenster und sperrt alle. → Nur im Fenster der Quelle. Nachgeprüft. |

## Weg hinaus × Art der Arbeit (heute)

F = gefragt, A = abgelehnt mit Hinweis, ✗ = still weg, – = bleibt oder kommt nicht vor.

| Weg | ausstehend | geschrieben | Entwurf | Formularwert | Zelleingabe | DDL läuft | LOB-Editor |
|---|---|---|---|---|---|---|---|
| Tab schließen | F | – | F | F | F | – | – |
| Workspace schließen | F | F | ✗ | ✗ wenn ungültig | meist ausstehend | ✗ | ✗ im Tab-Fenster |
| Trennen, Gruppe, Löschen, geänderte Einstellungen | F | F | ✗ | ✗ wenn ungültig | meist ausstehend | ✗ | ✗ im Tab-Fenster |
| dieselben, Neu verbinden; Verbindung verloren | F | F | F | F | ✗ | ✗ | ✗ |
| Verbindung verschieben | – | – | – | übernommen / A | ✗ per Taste | A | ✗ im Tab-Fenster |
| Nebenfenster schließen, Tab-Fenster zurück | – | – | – | übernommen / A | A | A | ✗ |
| Beenden, Neustart für ein Update | F | F | ✗ | ✗ | ✗ | ✗ (Rollout: A) | ✗ |
| Beenden, Verbindung verloren | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| Windows meldet ab oder fährt herunter | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| Neuladen nach Absturz | F, bleibt aber | – | – | ✗ | ✗ | – | ✗ |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | WS-S1, WL4 | **Eine Stelle für „was ginge verloren“.** Heute gibt es fünf Definitionen: `SummaryOf.HasWork`, `LostWork.Of`, `CloseTabQuestion.For`, `Refusal`, `CanExit`. `LostWork` wird zur einen Quelle für alle Verbindungen (ausstehend, geschrieben, Entwurf, getippt, LOB, laufende Arbeit, Commit unterwegs); Beenden, Trennen, Schließen, automatisches Neuverbinden und der native Weg fragen nur sie, nach der Antwort noch einmal. Behebt A2, A4, A5, A6 und Teile von A7. | M |
| B2 | WT (App-Host) | **Entscheidungen des Hosts in testbaren Zustand:** ob das Fenster schließt, fragt oder nativ fragt (`ExitGuard`), und wann eine abgestürzte Seite neu lädt oder fragt (heute in `WebViewCrashGuard`, an `CoreWebView2` gebunden). Trägt A9 bis A12. | M |
| B3 | WG3, WG5, WG7 | **Eine Regel „das Fenster der Verbindung macht es“** für Schreiben, Neuverbinden, Freischalten und Verbinden, statt je Weg eine eigene Weiterleitung. Behebt A8, A14, A15, A30. | S–M |
| B4 | WG1, WT1 | Die Überladung `DisconnectAsync()` ohne Verbindung entfernen (A13); einziger anderer Nutzer: `StatusBar.razor:41`. | S |

## Teil C – Tests

Mutations-Stichprobe: 107 Brüche, je gegen UI.Tests (1775) und, wo Core betroffen war, Core.Tests (4568). **22 fängt ein Test, 85 keiner**; davon sind 10 unschädlich, weil eine zweite Stelle dasselbe absichert, **75 sind Lücken**. Für 70 Lücken gibt es eine Probe: grün auf dem heutigen Code, rot mit dem Bruch (Scratchpad, für R14; die C#-Proben liefen noch einmal mit, rot waren nur die drei zu A9, A13 und A14). Hub, Fenster und `windows.json` sind gut getestet; ungetestet sind der `ExitGuard`, das Tab-Fenster, die Dialoge und Menüs des Ablaufs und der App-Host.

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | WT4 | **S** Die Verdrahtung des `ExitGuard` (`ShellController.cs:175-200, 405-410`) hat keinen Test: Beenden ganz ohne Frage fiele nicht auf. → `TestApp` mit `ExitGuard` verdrahten, sechs Proben. |
| C2 | WT5 | **S** Beenden mit Arbeit einer nicht gezeigten Verbindung; gescheiterter Commit bzw. gescheitertes Schreiben im Absturzweg (`WL.Connections.cs:266`, `WL.cs:499, 509, 521`). → Fälle in `ConnectionLostTests`. |
| C3 | WT6 | **S** Einen Workspace mit offener Arbeit schließen (`WL.cs:221`). → `WorkspaceLifecycleTests`. |
| C4 | WT7 | **S** Klick auf eine verlorene Verbindung zeigt sie nur (`WL.Connections.cs:30-34`). → Fall „Umschalter“ in `LostWorkTests`. |
| C5 | WT8 | **S** Der Haken „Produktion“ erreicht offene Verbindungen (`ShellController.cs:205`); `EnvironmentFlagTests` ruft den Hub selbst auf und überspringt die Verdrahtung. → Die Aufrufe dort streichen. |
| C6 | WT9 | **M** Der Weg vom getippten Wert zur Ablehnung (Tasten, beide Shells, Tab-Leiste, `shortcuts.js`). → `ShellControllerTests`, neue `SatelliteShellTests`, `TabBarTests`, `tests/js/shortcuts.test.mjs`. |
| C7 | WT10 | **M** Menüs und Dialoge treffen die gemeinte Verbindung (`ConnectionMenuBody:59`, `ConnectionSwitcher:369`, `DialogHost:79, 214`). |
| C8 | WT11 | **M** Umzug, Tab-Fenster und Schließen bei Export, Halt oder zweiter Verbindung (`WL.Windows.cs:72, 105`, `WL.Satellites.cs:92`). |
| C9 | WT12–WT15 | **M** Speichern vor dem Schließen (`WorkspaceManager.cs:273`); „Alle verwerfen“ während eines Schreibens (`WL.cs:633`); geschriebene Änderungen in `LostWork.cs:27`; `Forget` beim Trennen (`WL.Connections.cs:304`). |
| C10 | WT16, WT17 | **M** Links zwischen Fenstern; Tab-Fenster, dessen Tab, Workspace oder Verbindung nicht wiederkommt. |
| C11 | WT18 | **M** Agenten-Anfrage im falschen Fenster; der vorhandene Test merkt es nicht, weil Tabs allen Fenstern gehören. → Hinweis und Vorschlag beider Fenster prüfen. |
| C12 | WT19, WT20 | **M** Start und Ende der Shell (wartendes Verbinden, Rollout-Veto, App-Dateien, tote Shell); Tasten hinter Dialogen. |
| C13 | WT21, WT22 | **K** Rest der Stichprobe; dazu ein Test, dass Freischaltung und Sperre einen Umzug überstehen (hält heute, war nirgends festgehalten). |
| C14 | – | Regressionstests für die nachgestellten Befunde aus den Nachstell-Tests des Reviews. |

### Überflüssig

| # | IDs | Test | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|---|
| C15 | WT | `CloseTabTests.A_table_tab_without_pending_changes_closes_at_once` | streichen | vier andere (Gegenprobe gemacht) |
| C16 | WT | `ConnectionHubTests.A_connected_scope_needs_no_connect` | streichen | `RolloutServiceTests.A_target_connects_in_the_background…` (Gegenprobe gemacht) |

### Mutations-Stichprobe

„–“ = kein Test fängt den Bruch, „P“ = Probe vorhanden. `WL.C`/`WL.W`/`WL.S` = `WorkspaceLifecycle.Connections`/`.Windows`/`.Satellites.cs`, `CTL` = `ShellController.cs`, `Tabs` = `ShellState.Tabs.cs`; ein Ort nur mit Zeile meint die Datei darüber. Die Spalte „Lücke“ nennt die Zeile in Teil C. App-Host nicht gebrochen: Es gibt kein Testprojekt dafür (B2, Backlog `bugs.md`).

| Nr. | Bruch | Ort | Inv. | gefangen von | Lücke |
|---|---|---|---|---|---|
| M01 | Besitzer nicht gemerkt | `ConnectionHub:316` | 2 | 21 Tests | nein |
| M02 | geschlossenes Fenster behält Verbindungen | `:194` | 2 | `A_closed_window_gives…` + 1 | nein |
| M03 | `CloseWindow` meldet nichts | `:208` | 2 | – | C13 P |
| M04 | Umzug in geschlossenes Fenster | `:222` | 2 | 2 Tests | nein |
| M05 | altes Fenster zeigt weiter | `:227` | 2 | `A_moved_connection_keeps…` | nein |
| M06 | geschlossene bleibt in `_owners` | `:377` | 2 | – | C13 (nur Speicher) |
| M07 | Umzug einer nicht offenen | `:222` | 2 | – | C13 P |
| M08 | bekanntes Fenster doppelt | `:171` | 2 | – | C10 P |
| M09 | App-Ende ohne vorheriges Speichern | `:430` | 1 | – | nein, `Detach` speichert selbst |
| M10 | fremde Verbindung hier gezeigt | `ShellWindow:94` | 2 | 2 Tests | nein |
| M11 | Fenster nicht nach vorn | `:98` | 2 | 1 Test | nein |
| M12 | zeigt Verbindung eines anderen | `:196` | 2 | `Closing_a_connection_of_another…` | nein |
| M13 | `ShowPrevious` ungeprüft | `:120` | 2 | – | nein, `Leave` räumt |
| M14 | `Previous` bleibt | `:186` | 2 | `Disconnecting_a_group_takes…` | nein |
| M15 | Wartendes läuft erneut | `:154` | 2 | – | C12 P |
| M16 | Nebenfenster setzt Guard | `CTL:175` | 1 | – | C1 P |
| M17 | Nebenfenster räumt Guard ab | `:405` | 1 | – | C1 P |
| M18 | `CanExit` immer wahr | `:177` | 1 | – | C1 P |
| M19 | `RequestExit` ohne Frage | `:178` | 1 | – | C1 P |
| M20 | `PendingChanges` = 0 | `:190` | 1 | – | C1 P |
| M21 | `FinishAll` immer Erfolg | `:182` | 1 | – | C1 P |
| M22 | ohne `Owns` | `:371` | 2 | – | C13 P |
| M23 | weggezogene weiter verfolgt | `:318` | 2 | – | nein, `Owns` sichert |
| M24 | Profil nicht übernommen | `:205` | 3 | – | C5 P |
| M25 | alte Shell nimmt Fenster | `:400` | 2 | – | C12 P |
| M26 | gemerktes Fenster nicht vorn | `:248` | 2 | – | C13 |
| M27 | offene öffnet gemerktes Fenster | `:241` | 2 | – | nein, solange `windows.json` nachgeführt ist |
| M28 | Link ohne gemerktes Fenster | `:268` | 2 | – | C10 P |
| M29 | Link in geschlossenes | `:269` | 2 | – | C10 P |
| M30 | Link holt nicht nach vorn | `:279` | 2 | – | C10 P |
| M31 | `IsMain` entfällt | `:241` | 2 | Absturz (Rekursion) | nein |
| M32 | Verbinden nicht weitergeleitet | `WL.C:20` | 2 | `Connecting_a_failed_connection…` | nein |
| M33 | anderes Fenster nicht vorn | `:23` | 2 | – | C13 P |
| M34 | verlorene wird neu verbunden | `:32` | 1 | – | C4 P |
| M35 | neu verbinden trotz getrennt | `:117` | 2 | – | nein, Verbindung ist entsorgt |
| M36 | `DropLost` ohne `ClearWorkspaces` | `:166` | 2 | 4 Tests | nein |
| M37 | `DropLost` ohne `SaveTabs` | `:165` | 1 | – | nein, `Dirty` speichert (gelesen, nicht bewiesen) |
| M38 | Trennen ohne `SaveTabs` | `:303` | 1 | – | nein, wie M37 |
| M39 | Trennen ohne `Forget` | `:304` | 2 | – | C9 P |
| M40 | gelöscht: Satellit bleibt | `:330` | 2 | – | C10 P |
| M41 | gelöscht: Dateien bleiben | `:333` | – | – | C13 P |
| M42 | Beenden fragt nur zur gezeigten | `:266` | 1 | – | C2 P |
| M43 | `CanExit` nur zur gezeigten | `:223` | 1 | 2 Tests | nein |
| M44 | Trennen ohne Verlustfrage | `WorkspaceLifecycle:443` | 1 | `Pending_changes_are_named…` | nein |
| M45 | gelöschte im Hintergrund verbunden | `WL.C:66` | 2 | `RolloutServiceTests` | nein |
| M46 | `FinishAll` trotz Fehler weiter | `WorkspaceLifecycle:499` | 1 | – | C2 P |
| M47 | `FlushAll` trotz Fehler wahr | `:521` | 1 | – | C2 P |
| M48 | zählt nur die gezeigte | `:509` | 1 | – | C2 P |
| M49 | Antwort ohne `KeptForWrite` | `:633` | 1 | – | C9 P |
| M50 | Workspace zu ohne Frage | `:221` | 1 | – | C3 P |
| M51 | Angebot bleibt stehen | `WL.C:176` | 3 | 2 Tests | nein |
| M52 | Geschriebenes nicht genannt | `LostWork:27` | 1 | – | C9 P |
| M53 | Freischalt-Dialog bleibt | `WorkspaceLifecycle:75` | 3 | – | C13 P |
| M54 | Umzug trotz Export | `WL.W:105` | 1 | – | C8 P |
| M55 | nur erste Verbindung geprüft | `:72` | 1 | – | C8 P |
| M56 | neues Fenster verbindet nicht | `:21` | 2 | – | C13 P |
| M57 | Satellit trotz Halt | `WL.S:92` | 1 | – | C8 P |
| M58 | Satellit trotz Export | `:92` | 1 | – | C8 P |
| M59 | Satellit ohne Formularprüfung | `:97` | 1 | – | C6 P |
| M60 | nach dem Warten nicht neu geprüft | `:55` | 2 | – | nein, zwei Folgeprüfungen |
| M61 | Umzug trotz Halt | `WL.W:105` | 1 | `A_write_problem_shows…` | nein |
| M62 | Entwurf: Satellit bleibt | `Tabs:112` | 2 | – | C10 P |
| M63 | Arbeit der Tabs läuft weiter | `:123` | 2 | `WatchedTabTests` | nein |
| M64 | Satellit nimmt fremden Tab | `:1350` | 2 | – | C10 P |
| M65 | wartet ewig (Tab) | `:1352` | 2 | – | C10 P |
| M66 | wartet ewig (Workspace) | `:74` | 2 | – | C10 P |
| M67 | Tab aktiv und Satellit | `:1353` | 2 | – | C10 P |
| M68 | geschlossener Workspace arbeitet | `:67` | 2 | `DataDiffTests` | nein |
| M69 | Link bleibt hier | `ShellState.Pending:39` | 2 | – | C10 P |
| M70 | Taste Satellit ohne „getippt“ | `ShellActions:91` | 1 | – | C6 P |
| M71 | Taste Schließen ebenso | `:87` | 1 | – | C6 P |
| M72 | Taste Alle schließen ebenso | `:89` | 1 | – | C6 P |
| M73 | Vorschau mit Wert ersetzt | `Tabs:940` | 1 | 2 Tests | nein |
| M74 | Satellit schreibt trotz Sperre | `SatelliteActions:51` | 3 | – | nein, `FlushAsync` lehnt ab |
| M75 | abgebrochener Neustart läuft | `ExitGuard:59` | 1 | `UpdateStateTests` | nein |
| M76 | `IsExiting` nie gesetzt | `:73` | 1 | – | C13 P |
| M77 | Nebenfenster liest App-Dateien | `Shell.razor:381` | – | – | C12 P |
| M78 | „getippt“ immer falsch | `:648` | 1 | – | C6 P |
| M79 | `Typing` nicht gesetzt | `:376` | 1 | – | C6 P |
| M80 | Kürzel hinter Dialog | `:526` | 1, 2 | – | C12 P |
| M81 | Leistenfehler ohne Frage | `:607` | 1 | – | C12 P |
| M82 | Rollout-Veto fehlt | `:367` | 1 | – | C12 P |
| M83 | Controller nicht entsorgt | `:664` | 2 | – | C12 P |
| M84 | tote Shell meldet sich an | `:408` | 2 | – | C12 P |
| M85 | Kürzel hinter Dialog (Satellit) | `SatelliteShell:275` | 1, 2 | – | C12 P |
| M86 | „getippt“ immer falsch (Satellit) | `:333` | 1 | – | C6 P |
| M87 | folgt altem Fenster | `:205` | 2 | – | C13 P |
| M88 | „Verbinden“ nur im Hauptfenster | `:304` | 2 | – | nein, `ShellState.Connect` leitet weiter |
| M89 | „Zum Fenster“ ohne Workspace | `:314` | 2 | – | C13 P |
| M90 | Link zusätzlich hier | `LinkOpenDialog:197` | 2 | – | C10 P |
| M91 | Link nicht übergeben | `:195` | 2 | – | C10 P |
| M92 | Freischalten mit falschem Profil | `DialogHost:214` | 2, 3 | – | C7 P |
| M93 | Verwerfen committet | `:79` | 1 | – | C7 P |
| M94 | Menü trennt die gezeigte | `ConnectionMenuBody:59` | 2 | – | C7 P |
| M95 | Dialog bleibt hinten | `ModalFrame:73` | 2 | – | C13 P |
| M96 | ✕ ohne „getippt“ | `TabBar:438` | 1 | – | C6 P |
| M97 | Passwort-Dialog springt | `PasswordDialog:72` | 2 | – | C13 P |
| M98 | Speichern erst nach Schließen | `WorkspaceManager:273` | 1 | – | C9 P |
| M99 | getrennte verliert Fenster | `WindowLayout:148` | 2 | `A_connection_counts_in…` | nein |
| M100 | neuere Datei überschrieben | `:99` | – | `A_file_of_a_newer…` | nein |
| M101 | Workspace-Wechsel nicht geplant | `WorkspaceManager:318` | – | – | C13 |
| M102 | JS: Dialog nicht erkannt | `shortcuts.js:11` | 1, 2 | – | C6 P |
| M103 | JS: offene Zelle zählt nicht | `:21` | 1 | – | C6 P |
| M104 | JS: Editor-Text zählt nicht | `:22` | 1 | – | C6 P |
| M105 | kein Neuverbinden-Angebot | `ConnectionDialog:552` | 3 | – | C13 |
| M106 | Umschalter trennt die gezeigte | `ConnectionSwitcher:369` | 2 | – | C7 |
| M107 | Agent im falschen Fenster | `CTL:230` | 2 | – | C11 P |

## Teil D – Doku und Regeln

| # | IDs | Befund / Vorschlag |
|---|---|---|
| D1 | A2, A5 | `ui-windows.md`: Eine Rückfrage sperrt nur ihr Fenster. Wer nach der Antwort etwas verwirft, prüft den Stand neu; was verloren ginge, sagt nur `LostWork`. |
| D2 | A8, A14 | `ui-windows.md`: Der Satz „fragt danach neu, in welchem Fenster“ gilt auch für `WorkspaceEditing` und für Neuverbinden; auf die eine Stelle (B3) verweisen. |
| D3 | A3 | `app-host.md`: WPF ignoriert `Cancel` im `Closing`, wenn Windows die Sitzung beendet; ablehnen geht nur in `SessionEnding` (gemessen). |
| D4 | A10 | `app-host.md`, Kommentare in `CrashReload`, `ExitGuard` und `WebViewCrashGuard`: Ausstehendes überlebt das Neuladen, verloren gehen nur getippte Werte. |
| D5 | A15 | ADR 0065 sagt „nicht verschieben, solange eine Frage wartet“ – nach dem Fix stimmt es. |
| D6 | – | Backlog: `connections.md` „Frage vor dem Neuladen“ und „Beenden mit verlorener Verbindung“, `bugs.md` „In neuem Fenster öffnen“ und „Seite abgestürzt während eines Rollouts“, `compare-designer-audit.md` „beim Beenden danach fragen“ – erledigt mit R14. |

## Nicht bestätigt

- **Schließen neben Wiederöffnen verliert Workspace-Dateien (WS):** hält; nur eine im falschen Moment gesperrte Datei könnte den neueren Stand überschreiben.
- **Neue Shell verliert ihre Rückfragen an die alte (WT3, WG15):** Die alte Seite wird vor dem Start der neuen entsorgt (Quelle von ASP.NET Core gelesen, der Fork nicht). Bleibt als Schutz in A9.

## Fragen an den Nutzer

1. **A3 – Windows meldet ab oder fährt herunter:** Bei offener Arbeit das Ende ablehnen und fragen? Windows zeigt dann „FerretSharp verhindert das Herunterfahren“, und ein Neustart durch Windows Update wartet auf dich oder wird erzwungen. Die Alternative ist nur ein Hinweis beim nächsten Start.
2. **A10 – Neuladen nach einem Absturz:** Die Frage ganz streichen und immer neu laden? Ausstehendes bleibt erhalten. Das ändert deine Entscheidung vom 2026-12-10 („erst einmal unverändert“).
3. **A16 – Prod im Verlassen-Dialog:** Verbindung, Prod-Kennzeichen, Liste der Schreibvorgänge und roter Knopf wie beim normalen Commit. Einverstanden?
4. **A11 – Beenden mit abgestürzter Seite und stillem VPN:** Nach 15 s anbieten, die Sessions aufzugeben und zu beenden. Einverstanden?
5. **Umfang:** Alles (Teil A bis D) in **einem** Paket R14, Branch `wp/r14-review-connection-windows`, Release zusammen mit WP-119 und R13 als 3.84.0? Oder 3.84.0 ohne R14 und R14 als 3.85.0?

## Entscheidungen des Nutzers (2026-12-22)

„Vorschläge übernehmen“:
1. **A3** – Bei offener Arbeit lehnt FerretSharp das Ende der Windows-Sitzung ab und fragt; ein erzwungenes Ende nennt der nächste Start.
2. **A10** – Die Frage vor dem Neuladen nach einem Absturz entfällt, die Seite lädt immer neu (ersetzt die Entscheidung vom 2026-12-10).
3. **A16** – Der Verlassen-Dialog nennt immer die Verbindung, bei Prod mit Kennzeichen, Liste der Schreibvorgänge und rotem Knopf.
4. **A11** – Nach 15 s ohne Antwort bietet die native Frage an, die Sessions aufzugeben und zu beenden.
5. **Umfang** – Alles (Teil A bis D) in **einem** Paket R14, Release zusammen mit WP-119 und R13 als 3.84.0.

Für alle übrigen Punkte gelten die Vorschläge oben. Verdachtsfälle werden vor einer Änderung nachgestellt; was sich nicht bestätigt, kommt mit Begründung ins Protokoll.

## Anhang – Landkarte (Snapshot ed1263e6)

Nach den Hinweisen der Agenten ergänzt (E31–E33).

Pfade: `Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, `App/` = `src/FerretSharp.App/`. `WL` = `UI/State/Workspaces/WorkspaceLifecycle`.

### Träger und ihre Zustände

| Typ | Rolle | Zustände |
|---|---|---|
| `ConnectionHub` (Singleton) | offene Verbindungen (`_open`), Besitzer (`_owners`, sonst Hauptfenster), Fenster (`_windows`) | Verbindung: offen in Fenster X → verlässt `Open` → schließt (async); Fenster: offen / geschlossen |
| `ConnectionScope` | eine offene Verbindung mit DI-Scope | nicht verbunden / verbindet / verbunden / verloren (`Lost`) / gescheitert / entsorgt; `HiddenSince` |
| `ShellWindow` | ein Fenster: `Current`, `Previous`, `Controller`, `Typing`, wartende Aktionen (`WhenShown`) | ohne Shell (startet, lädt neu) / mit Shell / geschlossen |
| `ShellController` | Verdrahtung einer Shell mit ihrem Fenster; setzt `ExitGuard` (nur Hauptfenster), abonniert Hub und Scopes | gebaut → gestartet → entsorgt |
| `ShellState` | Zustand einer Seite: Seite, Dialoge, `CurrentConnection`, `ActiveWorkspace`, wartender Link/SQL | lebt mit der Seite |
| `AppWork` (Singleton) | Tabs aller Workspaces, Schreibvorgänge, Gates, Halte, Hintergrund-Lesen, Satelliten, beendete Beobachtungen | lebt mit der App |
| `WorkspaceManager` | gespeicherte Workspaces einer Verbindung, aktiver, Sitzungen, Freischaltung | nicht angehängt / vorab geöffnet / angehängt |
| `WorkspaceTabs`, `WorkspaceTab` | Tabs eines Workspaces; Tab in Leiste (`InBar`) oder Satellit | offen → `Leave` (geschlossen) bzw. `StopWork` (Verbindung weg) → aus `TabState` wiederhergestellt |
| `TabSatellite`, `TabSatellites` | Tab in eigenem Fenster | offen → wartet (`WaitingAt`) → `Resume` / `End` |
| `ExitGuard` | Veto und Frage beim Beenden, zwischen Host und Shell des Hauptfensters | Funktionen gesetzt / null (keine Shell); `IsExiting` |
| `CrashReload`, `WebViewCrashGuard` | Absturz des Renderers bzw. Browsers | lebt / tot (`_dead`) / neu geladen / `BrowserGone`; `Busy` |
| `WindowHost`, `ShellHostWindow`, `SatelliteHostWindow` | native Fenster | offen / fragt (`_askingToClose`) / genehmigt / schließt; `_ending` |
| `WindowLayout` | `windows.json`: Plätze und zuletzt gezeigte Verbindungen | gelesen / neuer (nur im Speicher) |
| `LostWork`, `LeaveRequest`, `CloseTabQuestion`, `CloseTabsQuestion`, `DropWorkQuestion` | die Rückfragen | gestellt / beantwortet / von der nächsten ersetzt |

### Eintrittspunkte

**Verbinden und Zeigen**
- **E1 Verbinden durch den Nutzer:** Verbindungsseite (`ConnectionsPage:194`), Umschalter, Menü (`ConnectionMenuBody:50`), Taste der Verbindung (`Shell.OnShortcutCore`), „Nochmal versuchen“ (`ConnectionNotReady`), Vorlage (`TemplateConnectDialog`), Satellit „Verbinden“ (`SatelliteShell.Connect`) → `ShellState.Connect` → `OtherWindowOf` → anderes Fenster, sonst `ConnectInRememberedWindow` → `Hub.OpenWindow(id).ConnectWhenShown` bzw. dessen Shell, sonst `ConnectRequested` → `ShellController.OnConnectRequested` → `WL.ConnectAsync` → `ShellWindow.Show(profile)` → `Hub.OpenIn` → `Task.Run(ConnectAsync)`.
- **E2 Verbinden direkt über den Lifecycle** (ohne E1s Weiterleitung über `ShellState.Connect`): `PasswordDialog`, `LinkOpenDialog`, `AppStatementsPage`, `SchemaComparePage`, `SchemaDdlDialog`, `TableMenuBody`, `AddColumnsMenuItems` → `WL.ConnectAsync`; `RolloutDialog` → `ConnectInBackgroundAsync` → `ShellWindow.OpenInBackground`.
- **E3 Passwort fehlt:** `RequestPassword` → `PasswordDialog` → `Shell.Connect` bzw. `Lifecycle.ConnectAsync`; Abbruch → `CancelPassword` → `DropPendingFor`.
- **E4 Link von außen:** Startargument bzw. zweiter Start (`Program.Main` → `LinkPipe` → `LinkInbox`) → Hauptfenster `Shell.TakeLinks` → `LinkOpenDialog.OpenAsync` → `HandOverLink` (gemerktes bzw. zuletzt benutztes Fenster, `WhenShown`) oder `OpenLinkIn` + `ConnectAsync` → `OpenPendingLink` nach dem Verbinden.
- **E5 SQL in einer anderen Verbindung:** Schema-Vergleich, Kopieren → `ShellState.OpenSqlIn` → `_pendingSql` → `OpenPendingSql`; Tabellen über `OpenTableIn(workspaceId)`.
- **E6 Agent:** MCP → `AgentUiInbox` → irgendeine Shell (`TakeAgentRequests`) → `ShellController.HandleAgentRequest` → Fenster der Verbindung → `WL.Agent`.
- **E7 Zeigen einer offenen Verbindung oder eines Workspaces:** `ShellWindow.Show`/`ShowWorkspace`/`ShowPrevious` aus Umschalter, `WindowTag`, `StatusBar`, `ChangesPanel`, `LockHolderList`, `RunProgress`, `ReportPage`, `ServerLoadPage`, `RolloutService`, `RequestUnlock`, Hinweis-Links (`OpenModelDrift`), Alt+O.

**Wiederherstellen**
- **E8 Nach dem Verbinden:** `ActiveConnection` → `WorkspaceManager.AttachAsync` → `Changed` → `ShellController.OnScopeChanged` → `ShellState.SyncWorkspaces` → `Restored`/`Restore`/`RestoreTab` → `TabSatellite.Resume`/`End`, `ShowWatchEnd` → `ConfirmLinks` (C#-Modell) → `SchemaAfterConnect` → `CheckCachedSchemaAsync` → `RemoveVanishedTabs`.
- **E9 Speichern des Tab-Stands:** `ShellState.Dirty`/`Changed` → `WL.SaveTabs` → `WorkspaceManager.UpdateTabs` → `WorkspaceSaver` (1 s) bzw. `FlushAsync` beim Trennen und Beenden.
- **E10 Start der App:** `App.StartAsync` → `WindowLayout.LoadAsync` → `WindowHost.OpenMain`; nur das Hauptfenster.

**Fenster wechseln**
- **E11 Verschieben:** Menü, Palette, Taste (`ShellActions.OpenInNewWindow`) → `WL.OpenInNewWindow`/`MoveToWindow` → `Refusal` → `Hub.OpenWindow` → `Hub.Move` → `Changed` → `WindowHost.OnChanged` (natives Fenster) und beide Shells (`OnHubChanged`).
- **E12 Nebenfenster schließen:** nativ (✕, Alt+F4) → `ShellHostWindow.Closing` → `CloseRefusedAsync` → `Close` → `Hub.CloseWindow` → Hauptfenster; Seite tot, Shell fehlt oder App endet → ohne Frage; natives Fenster lässt sich nicht öffnen → `Hub.CloseWindow`.
- **E13 Tab in eigenes Fenster:** Tab-Menü, Ziehen (`TabBar:502`), Taste → `WL.ShowInOwnWindow` → `SatelliteRefusal` → `ShellState.ShowInOwnWindow` → `TabSatellites.Add` → `WindowHost.OnSatelliteOpened`.
- **E14 Tab zurück:** Knopf (`ReturnFromSatelliteAsync`), natives ✕ (`SatelliteHostWindow.Closing`), Ctrl+W (`SatelliteActions`) → `AppWork.Return`/`ShellState.ReturnFromSatellite`; Fenster ließ sich nicht öffnen → `Return`.
- **E15 Satellit endet von innen:** Tab geschlossen (`WorkspaceTab.Leave`), Workspace geschlossen, Verbindung gelöscht (`DeleteCoreAsync`), Tab nicht wiedergekommen → `End` → `WindowHost.OnSatelliteClosed`.
- **E16 Aktion aus dem Satelliten:** `SatelliteShell.OnShortcut` → `SatelliteActions`; Sprung, „Als SQL öffnen“ → `FocusedSatellite`, `OpeningWorkspace`, `Present`; Dialoge → `ModalFrame` → Fenster der Verbindung.

**Schließen und Trennen**
- **E17 Tab schließen:** ✕, Mittelklick, Taste, Tab-Menü (`CloseTabs`), Fehler im Tab (`TabFrame`), „Tabs schließen“ nach Fehler der Leiste (`CloseTabsAfterErrorAsync`) → `KeptForWrite` → `CloseTabQuestion` → `ShellState.CloseTab(s)`; ohne Nutzer: `RemoveVanishedTabs`, Ersetzen einer Vorschau (`CanReplace`).
- **E18 Workspace schließen/löschen:** `RequestCloseWorkspaceAsync` → `GuardAsync` → `Forget` → `WorkspaceManager.CloseAsync` → `SyncWorkspaces` (`Clear`).
- **E19 Trennen:** Menü, Umschalter, Gruppe (`DisconnectAllAsync`), nach Änderung (`ReconnectChangedAsync`), Löschen (`DeleteAsync`) → `GuardAsync` (`GuardLostAsync` → `GuardConnectedAsync` → `PendingLeave` → `LeaveAsync`) → `DisconnectCoreAsync` → `SaveTabs`, `Forget`, `ClearWorkspaces`, `Hub.CloseAsync`.
- **E20 Neu verbinden:** Banner (`ReconnectAsync`), Dialoge (`ReconnectInPlaceAsync`), von selbst (`AutoReconnect`) → `GuardReconnectAsync` → `DropLost` → `BeginReconnect`, `ClearWorkspaces`.
- **E21 Umgebung/Schreibschutz geändert:** `ConnectionManager.Changed` → jede Shell `OnConnectionsSaved` → `Hub.UseSaved` → `ActiveConnection.UseSaved`; danach `OfferReconnect` → `DialogHost` → `ReconnectChangedAsync`.

**Beenden**
- **E22 Hauptfenster schließen:** ✕/Alt+F4 → `ShellHostWindow.Closing` → `ExitGuard.CanExit` (`WL.CanExit`) → schließt sofort oder `RequestExit` → `RequestExitAsync` → Rollout-Hinweis / Export-Frage (`ExitCancellingExportsAsync`) / `GuardExitAsync` → `LeaveAsync` → `ApproveExit` → `Close` → `WindowHost.SaveOnEnd` → die übrigen Fenster schließen ohne Frage.
- **E23 Die App schließt sich selbst:** Update (`UpdateState.Restart`), nach Absturz (`StartAgain`), Fehler des Render-Threads (`App.OnRenderThreadFailure`) → `ExitGuard.RequestClose(onExit)` → `CloseRequested` → wie E22.
- **E24 `App.OnExit`:** Wachen aus → `Hub.DisposeAsync` (speichern, schließen, 5 s) → `host.StopAsync`/`Dispose` (8 s).
- **E25 Windows meldet ab oder fährt herunter:** `SessionEnding` (nur Log) → WPF beendet die Anwendung.
- **E26 Fehlstart, Ausnahmen:** `Start` → `Shutdown(1)`; `OnDispatcherUnhandledException`.

**Absturz der Seite**
- **E27 Renderer eines Fensters stürzt ab:** `WebViewCrashGuard.OnProcessFailed` → `ReloadAsync` → `CrashReload.DecideAsync` (`PendingChanges`, `FlushAll` über `ExitGuard`) → `core.Reload` → neue `Shell` → `ShellController.Start` übernimmt die offenen Verbindungen. Ebenso die Seite eines Satelliten (`SatelliteShell`).
- **E28 Zweiter Absturz oder Browser weg:** Frage nach Neustart → E23.
- **E29 Schließen mit toter Seite:** Hauptfenster → `FinishNativelyAsync` → `FinishAll`; Nebenfenster und Satellit → ohne Frage.
- **E30 Zweiter Start:** `Program.Main` → `InstanceLock` → `RunningInstance.BringForward`, Link → E4.

**Nachgetragen**
- **E31 Verlust und Abbruch:** Keep-alive (`Shell.OnKeepAliveLost` in jeder Shell), `DbCalls`, Aufwachen → `ReportLost`; „Abbrechen“ beim Verbinden (`ConnectionNotReady` → `CancelPendingConnect`).
- **E32 „Session trennen“:** Statusleiste, Verlassen-Dialog, `RunProgress` → `RequestResetSession` → `ResetSessionAsync`.
- **E33 Zweite Schritte aus einem Dialog:** Freischalten und Wiedersperren im Rollout (`RolloutService.RequestUnlock`, `LockAgainAsync`), Annehmen eines Agenten-Vorschlags, Neuverbinden-Angebot aus Vorlage und Import (`OfferReconnects`), „Reload“ der Fehlerleiste (`App/wwwroot/index.html`, ohne `WebViewCrashGuard`), „Trennen“ in `StatusBar.razor:41`.

### Dateien, ganz zu lesen (rund 9.000 Zeilen)

- `UI/State/Connections/`: `ConnectionHub` 449, `ShellWindow` 206, `AutoReconnect` 252, `AgentConnections` 69
- `UI/State/Workspaces/`: `WorkspaceLifecycle` 647, `.Connections` 339, `.Windows` 113, `.Satellites` 99, `AppWork` 84, `LostWork` 38
- `UI/State/Shell/`: `ShellController` 427, `ShellState.Pending` 153, `AgentUiInbox` 90, `ExitGuard` 82, `PendingOpen` 76, `CrashReload` 62
- `UI/State/Tabs/`: `TabSatellite` 192, `CloseTabQuestion` 93, `SatelliteActions` 81; `UI/State/Links/LinkInbox` 44; `UI/State/Host/WindowTitle` 37; `UI/State/Schema/SchemaAfterConnect` 45
- `UI/`: `Shell.razor` 693, `SatelliteShell.razor` 380
- `UI/Components/Shell/`: `LinkOpenDialog` 215, `LeaveDialog` 78, `ConnectionLostBanner` 58, `ConnectionNotReady` 58, `TabContent` 43, `TabFrame` 27; `UI/Components/Common/ModalFrame` 114
- `UI/Components/Connections/`: `ConnectionMenuBody` 156, `TemplateConnectDialog` 119, `ConnectionGroupMenuBody` 113, `PasswordDialog` 84, `ConnectionScopeView` 31, `WindowTag` 27
- `UI/wwwroot/js/shortcuts.js` 157
- `Core/Workspaces/`: `WorkspaceManager` 677, `WorkspaceStore` 165, `WindowLayout` 164, `WorkspaceSaver` 112
- `App/`: `App.xaml.cs` 466, `Program.cs` 149; `Services/`: `WindowHost` 386, `WebViewCrashGuard` 224, `VelopackUpdater` 113, `LinkPipe` 111, `RunningInstance` 57, `MinimizedPage` 19, `OwnerWindow` 13; `Views/`: `ShellHostWindow.xaml.cs` 190, `SatelliteHostWindow.xaml.cs` 105

### Nur die genannten Member (rund 1.000 Zeilen)

- `UI/State/Shell/ShellState`: `PrepareWrite`, `HasTypedValues`, `Connect`, `RequestPassword` … `CloseIncomingLink`, `OfferReconnect(s)`, `CancelReconnectOffer`, `Set`; `ShellState.Tabs`: `Shows`, `SyncWorkspaces`, `ClearWorkspaces`, `ShowConnection`, `FollowCurrent`, `OpenTableIn`, `Insert` … `Present`, `ShowTab`, `ActivateTab`, `CloseTab(s)`, `ShowInOwnWindow`, `ReturnFromSatellite`, `CloseAllTabs`, `ReopenClosedTab`, `RemoveVanishedTabs`, `RequestTabCommand`, `Restored`, `SameTab`, `Restore`
- `UI/State/Tabs/`: `WorkspaceTabs` (`Remove`, `RemoveAll`, `Clear`, `LeftBar`, `Activate`, `Bar`, `RememberClosed`), `WorkspaceTab` (`StopWork`, `Leave`, `InBar`, `IsSaved`, `Save`)
- `UI/State/Workspaces/WorkspaceEditing`: `GateOf`, `HoldsSession`, `Halt`/`HasHalt`, `SummaryOf`, `WithWork`, `Forget`, `CommitAsync`/`RollbackAsync` (nur was `LeaveAsync` und `FinishAllAsync` davon bekommen); `WL.Agent` (`HandleAgentRequest`, `ConnectionOf`, Zeile 350 ff.); `WL.Schema` (`ShellOf`, `OpenModelDrift`, `CheckCachedSchemaAsync`)
- `UI/State/Settings/UpdateState.Restart`; `UI/State/Shell/ShellActions` (Tab, Fenster, Verbindung); `UI/Components/Shell/DialogHost` (wer die Rückfragen zeigt und für welche Verbindung); `UI/Components/Shell/TabBar` (Schließen, Ziehen, Menü); `Core/Connections/ActiveConnection` (`UseSaved`, `BeginReconnect`), `Core/Workspaces/WorkspaceSessions` (`Attach`, `Detach`, Freischaltung)
