# WP-103 Frei definierbare Umgebungen, „Produktiv“ als Haken → Release 3.75.0

Idee des Nutzers (2026-12-05): statt der festen Umgebungen Dev/Test/Prod/Sonstige eine frei definierbare Liste, Prod als zusätzlicher Haken. Branch `wp/103-custom-environments`, ADR 0060.

## Ausgangslage
`ConnectionKind` (Enum, im JSON `dev`/`test`/`prod`/`other`) mischte Aussehen und Schutz. Wirkung hatte nur `Prod`: etwa 15 Stellen fragten `Kind == ConnectionKind.Prod` ab (Read-only-Vorgabe `IsReadOnlyByDefault`, `MasksValues`, Freischalten mit eingetipptem Namen, Bestätigungen in SQL- und LINQ-Ansicht, Warnungen in `WorkspaceLifecycle`, Agenten, Import „ein überschriebenes Prod bleibt Prod“). Dev/Test/Sonstige änderten nur Farbe, Kürzel, Sortierung und Suche.

## Entscheidungen des Nutzers
- 2026-12-05, beim Planen (nach den Empfehlungen von Claude):
  - Umgebungen frei definierbar, **Produktion ist ein Haken an der Umgebung**, nicht an der Verbindung; eine einzelne Verbindung sichert weiter ihr Schalter „Schreibgeschützt“.
  - **Eine globale Liste**, keine je Gruppe oder Kunde. Eingebaut bleiben die vier bisherigen.
  - **Farbe aus einer festen Palette ohne Rot**; Rot ist produktiv und umgekehrt.
  - **„Sonstige“ bleibt eingebaut**, umbenennbar, nicht löschbar (Ziel des Imports); Dev, Test und Prod löschbar, sobald keine Verbindung sie nutzt.
- 2026-12-05, zum Start (`/ship-wp`):
  - **Die Haken der eingebauten sind fest:** Dev, Test, Sonstige nie produktiv, Prod immer.
  - **`Kind` bleibt der Name im Code** (der Vorschlag „wird zu `Environment`“ entfällt).
  - **Bestehende Verbindungen ändern sich nicht:** Prod bleibt schreibgeschützt, Test nicht. Schreibgeschützt steht an der Verbindung, aus der Umgebung kommt nur die Vorgabe.

## Gebaut
- **Core:** `ConnectionKind` als Werttyp mit Id (Konverter liest alte Enum-Namen und Zahlen 0–3), `ConnectionEnvironment`/`ConnectionEnvironments` (Liste, `From` normalisiert, `Problems`, `LoseProtection`, `With` für den Import), `ConnectionProfile.IsProduction` als einzige Stelle, nicht aufgelöste eigene Umgebung = produktiv. `ConnectionStore` liest und schreibt `ConnectionsFile` (Profile und Liste), Version 2 nur bei abweichender Liste oder eigener Umgebung. `ConnectionManager.Environments`, `SaveEnvironmentsAsync` (lehnt ab, was `Problems` meldet), jedes Profil aufgelöst. `SessionDiffers` vergleicht Id und Haken.
- **Import/Export:** Export trägt die genutzten eigenen Umgebungen; Import legt unbekannte mit an (`ConnectionImportPlan.NewEnvironments`), bekannte behalten die Definition dieses Rechners; schreibgeschützt, wenn die Umgebung hier oder in der Datei produktiv ist. `ConnectionKindGuess.Refine` findet eigene Umgebungen im Namen.
- **Suche/Sortierung:** `ConnectionSearch` sucht Id, Name und Kürzel der Umgebung und sortiert eine Gruppe nach der Reihenfolge der Liste (alle Aufrufer geben die Liste mit).
- **Agenten:** `list_connections` mit Namen der Umgebung und `production`; `run_select` und `propose_changes` fragen `IsProduction`.
- **UI:** `ConnectionKindInfo` aus der Liste, Palette `--env-1 … --env-8`, Klassen `kind-env env-cN`/`env-prod`. Dialog „Umgebungen verwalten…“ (`EnvironmentsDialog`, `EnvironmentsDraft`) von der Verbindungsseite (Menü der Seite) und aus dem Verbindungsdialog. Der Verbindungsdialog listet alle Umgebungen, eine fehlende zusätzlich mit Fehler „Wähle eine Umgebung“; eine neue Verbindung startet in Dev oder, wenn gelöscht, in der ersten der Liste.
- **Tests:** Core `ConnectionEnvironmentsTests`, alte Dateien und Versionen in `ConnectionStoreTests`, Manager, `AppliesAtOnce`, Import (eigene produktive Umgebung, bekannte Id ohne Haken), `Refine`, Suche, Agenten; `ArchitectureTests.Production_is_asked_by_its_flag_never_by_comparing_with_Prod`. UI `EnvironmentsDraftTests` (Löschen, Farbe, Reihenfolge, Formular), bUnit `EnvironmentsDialogTests` (Haken wegnehmen nennt die Verbindungen, Gegenprobe gemacht).

## E2E (2026-12-05)
Eigener Container `ferret-wp103`, Testinstanz mit einer alten `connections.json` (Version 1: Prod schreibgeschützt, Test und Sonstige beschreibbar). Echte Windows-Klicks (`Invoke-RealClick.ps1`), Text per CDP.
- Die alte Datei liest sich unverändert: Prod rot, Test grün, Sonstige grau, Reihenfolge wie bisher; die Datei bleibt beim Start unberührt.
- Dialog über das Menü der Verbindungsseite und verschachtelt über den Link im Verbindungsdialog; neue Umgebung „Abnahme“ (erste freie Farbe, Hinweis „braucht einen Namen“, Speichern gesperrt), Haken → rot, Farbwahl gesperrt. Gespeichert: `version` 2 mit der Liste, Prod bleibt `readOnly: true`, Test `false`.
- Verbindung in „Abnahme“ verschoben (Schreibgeschützt bleibt wie gespeichert), verbunden: roter Rahmen, Badge „PROD · BEARBEITBAR“, Kürzel „ABN“ rot.
- Haken bei offener Session weggenommen: Hinweis nennt die Verbindung, „Trotzdem speichern“ rot; der offene Verbindungsdialog zeigt die Umgebung sofort blau, die Session bleibt geschützt bis zum Trennen; nach neuem Verbinden kein Rahmen, Badge „BEARBEITBAR“. Esc schließt den Dialog. Hell und dunkel angesehen. Log ohne Warnungen und Fehler.
- **Gefunden und behoben:** `display: flex` an der ersten Zelle brach die Tabellenzeilen (zu hoch, ↑/↓/✕ untereinander); der vertikal zentrierte Dialog sprang bei jedem Hinweis, ein Klick traf dabei das Kürzel der Zeile darüber – jetzt oben verankert (beides in `ui-css.md`).

## Abweichungen vom Plan (Vorschläge, nicht bestätigt)
- **↑/↓ statt Ziehen** im Dialog – einfacher, per Tastatur bedienbar.
- **„Umgebungen verwalten…“ statt „Neue Umgebung…“** im Verbindungsdialog: Der Link öffnet denselben Dialog über dem Verbindungsdialog.
- **Bestätigung nur beim Wegnehmen des Hakens**, nicht beim Umhängen einer Verbindung in eine andere Umgebung (das war schon bisher ohne Rückfrage, wie „Art von Prod auf Test“); Löschen geht nur bei unbenutzten Umgebungen.
- **Badge und Bestätigungen sagen weiter „PROD“** für jede Umgebung mit Haken, nicht das Kürzel der Umgebung.
- Ein eigener Name gleich dem übersetzten Namen einer eingebauten (z. B. „Test“) wird nicht abgelehnt; `Problems` vergleicht nur eingetippte Namen.

## Offen / Backlog
- DBeaver-Verbindungstypen (eigene Namen und Farben) als Umgebungen übernehmen.

## Nachtrag: Code-Review (2026-12-05)
Unabhängiger Reviewer (eigener Agent), Befunde nachgeprüft. Entscheidung des Nutzers: „Ja, alle beheben“, zu #1 und #3 wie vorgeschlagen.
1. M – Haken bei offener Session dazugesetzt: blieb bis zum Trennen ungeschützt → **behoben**: `ConnectionProfile.AppliesAtOnce`, mehr Schutz wirkt sofort, Wegnehmen erst nach dem Neuverbinden; „Neu verbinden“ im Banner nimmt das gespeicherte Profil (war vorher schon so, WP-103 machte es leichter erreichbar). Tests `EnvironmentFlagTests`, Theory in `ConnectionProfileTests`.
2. M – Gelöschte eingebaute Umgebung kam per Import (Raten, Export) als unbekannte Id und sperrte den Umgebungsdialog → **behoben**: Der Import legt sie mit an; der Dialog zeigt jede benutzte, fehlende Umgebung als eigene Zeile.
3. M – Gleichnamige eigene Umgebung eines Kollegen kam doppelt → **behoben**: gleicher Name und gleicher Haken = die eigene, sonst „Name (2)“; im Import-Select „· Prod“ bei produktiven.
4. M – Beliebig viele Umgebungen aus einer Importdatei (O(n²), Hänger) → **behoben**: nur genutzte, höchstens 100 (`ImportLimits.MaxEnvironments`).
5. K – Namen und Kürzel aus Dateien ungeprüft → **behoben**: Steuer- und Formatzeichen raus, auf die Grenzen des Dialogs gekürzt, eigene ohne Namen heißt „Umgebung ohne Namen“; Agenten lesen „Unknown“ statt einer fremden Id.
6. K – Neue Verbindung: Haken im verschachtelten Dialog änderte die Read-only-Vorgabe nicht → **behoben** (`ConnectionForm.Environments`).
7. K – Architekturtest fing `Equals` und `"prod"`-Vergleiche nicht → **behoben**.
8. K – `AgentConnections.Effective` mit eigener produktiver Umgebung ungetestet → **Test ergänzt**.

Zweiter Durchgang (Fix-Commits): alle acht abgedeckt, nichts kaputt. Drei neue kleine Punkte, Entscheidung des Nutzers: „Ja, beheben“:
9. K – Ersatzname „Umgebung ohne Namen“ war für alle gleich, der Import legte zwei namenlose Umgebungen mit gleichem Haken zusammen → **behoben**: Ersatzname mit dem Ende der Id.
10. K – Import-Select zeigte die eingebaute Prod als „Produktion · Prod“ → **behoben**: Zusatz nur, wo das Label es nicht schon sagt.
11. K – `SessionDiffers` hatte keinen Aufrufer mehr → **entfernt**, Tests und Doku auf `AppliesAtOnce`.

E2E der Review-Fixes (2026-12-05, gleicher Container, echte Klicks):
- Von Hand eingetragene Verbindung in einer fehlenden Umgebung: Der Dialog zeigt dafür eine rote Zeile (1 Verbindung, „braucht einen Namen“), mit Namen speicherbar. **Gefunden und behoben:** Die Zeile hatte Farbe 0 und wäre ohne Haken grau gewesen; sie bekommt jetzt eine freie Farbe.
- „Abnahme“ bei offener Verbindung mit Haken gespeichert: sofort roter Rahmen und Badge „PROD · BEARBEITBAR“, ohne neues Verbinden.
- „Entwicklung“ gelöscht, dann DBeaver-Import (`--import-appdata`): „ERP Development“ bringt „Entwicklung“ zurück, „Kasse Abnahme“ wird als „Abnahme · Prod (geraten)“ erkannt und schreibgeschützt gespeichert. Die eingebaute Prod heißt im Select nur „Produktion“. Danach öffnet der Umgebungsdialog ohne Fehler. Log ohne Warnungen und Fehler.
- Nicht per E2E: Namensabgleich mit einer FerretSharp-Datei („Datei wählen…“ ist ein nativer Dialog, `e2e-testing.md`) – geprüft über einen echten Export in `ConnectionImportPlanTests`.

Vorher schon da, auf Wunsch des Nutzers in `docs/backlog.md`: `CopyTarget.Kind` wird nirgends gelesen; `.env-prod .kind-badge` greift im Verbindungsmenü nicht (wie früher `kind-prod`). ADR 0060 sagte „Vorgabe beim Wechseln“ – korrigiert, gilt nur beim Anlegen.

## Weitere Stellen im Code
Aus dem Index übernommen: `Transfer/*`.
