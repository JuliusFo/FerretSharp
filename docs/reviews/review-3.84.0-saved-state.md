# Tiefen-Review Gespeicherter Stand 3.84.0 (2026-12-26)

Der Ablauf wurde noch nie vollständig gelesen: alles, was die App in ihrem Datenordner hält und zurückbringt, von der Änderung in der Oberfläche bis zu den Bytes auf der Platte und zurück nach Neustart, Absturz, Neuverbinden oder Update.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`saved-state`).

Gelesen hat ein Agent, nur lesend, ohne Tests auszuführen (Stand `1caeafba`, 3.84.0 plus Unreleased). Die beiden schweren Befunde sind danach ein zweites Mal am Code geprüft.

**Belege:**
- **Nachgestellt** = der Test des Fixes scheitert, sobald er zurückgenommen ist.
- **Gemessen** = Zahl im Protokoll von R28.
- **Am Code** = im Code verfolgt, nicht ausgeführt.

**Ergebnis:** 2× S, 3× M, 8× K. alle behoben, GS7 zum Teil: Kopien und unlesbare Dateien werden genannt, nicht gelöscht. Umgesetzt als R28 (Branch `wp/r28-review-saved-state`, Protokoll `docs/work-packages/r28-review-saved-state.md`, Release 3.85.0, dort auch der Code-Review und was in der App geprüft ist).

Schwere: **S** Datenverlust, Leck oder die App startet nicht mehr · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R28 |
|---|---|---|
| 1 | Nichts, was der Nutzer gemacht hat, geht still verloren: SQL-Text, Filter, Layout, Einstellungen, Verbindungen. Eine Datei, die beschädigt, neuer, gesperrt oder nicht erreichbar ist, wird nie durch einen leeren oder älteren Stand ersetzt; der Nutzer erfährt es | Lücke: **GS1**, **GS2**, GS3, GS13. Beschädigt und neuer hält bei Verbindungen, Workspaces, Favoriten, Vorlagen und Vergleichen |
| 2 | Geschrieben wird ganz oder gar nicht und in Reihenfolge: Der neueste Stand gewinnt, auch bei zwei Fenstern, beim Beenden und während des Wiederherstellens | Hält, Rand GS6. Zwei Instanzen hindert `InstanceLock`, außer im Fall von GS1 |
| 3 | Wiederherstellen bringt zurück, was da war, jeden Tab auf seiner Verbindung und in seinem Workspace; was gerade nicht passt, bleibt oder wird genannt und fällt nicht mit dem nächsten Speichern weg | Lücke: GS3, GS5, GS12. Verknüpfungen über das C#-Modell warten richtig |
| 4 | Eine neuere App liest jede ältere Datei; eine ältere zerstört keine neuere | Das Erste hält. Das Zweite nur bei höherer Versionsnummer, siehe „Kein Befund“ |
| 5 | Kein Passwort in einer Datei; für Verlauf und Workspace-Dateien gilt, was CLAUDE.md §2 über Produktion sagt | Passwörter halten. Lücke: GS8, Reste GS7 |
| 6 | Ein von Hand oder von einem anderen Programm geänderter Wert lässt die App nicht beim Start scheitern, füllt nicht den Speicher und führt nicht zu Schreiben oder Löschen außerhalb des Datenordners | Start und Pfade halten. Lücke: GS9, GS10, GS11 |
| 7 | Speichern hält den UI-Thread nicht spürbar auf | Hält nur für Workspaces und Fensterlayout: GS4 |

Drei Ursachen tragen die schwereren Befunde:
- **„Nicht erreichbar“ galt als „fehlt“** (GS1).
- **Nicht gespeichert zählte nicht als Arbeit, die verloren gehen kann** (GS2).
- **„Gerade nicht bekannt“ galt als „weg“** (GS3, GS5, GS12, GS13).

## Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`, `App` = `FerretSharp.App`.

### Schwer

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| GS1 | `Core/IO/VersionedJsonFile`, `App/Program`, `ConnectionStore`, `SettingsStore`, `UserListFile` | **War der Datenordner beim Start nicht erreichbar, startete die App leer, und das nächste Speichern ersetzte alles.** `%APPDATA%` auf einer umgeleiteten Freigabe, VPN noch nicht verbunden: `InstanceLock` wirft, `Main` startet ohne Sperre weiter. `File.Exists` sagt bei jedem Fehler „nein“, also Standardwerte und keine Verbindungen, ohne Meldung. Kommt die Freigabe zurück, ersetzt die erste neue Verbindung `connections.json`, der erste Schalter `settings.json`, das Beenden `windows.json`, ohne Kopie.<br>→ „Fehlt“ nur, wenn das Öffnen selbst „nicht gefunden“ sagt; ohne Datenordner nicht starten; wer „fehlt“ geladen hat, ersetzt keine Datei, die jetzt da ist. | nachgestellt, ohne echte Freigabe | behoben |
| GS2 | `Core/Workspaces/WorkspaceManager`, `WorkspaceSaver`, `UI/State/Workspaces/WorkspaceLifecycle.Connections`, `LostWork`, `AutoReconnect` | **Was sich nicht speichern ließ, ging beim Neuverbinden, Trennen und Beenden still verloren.** Platte voll oder Datei gehalten: Der Stand liegt nur im Speicher. `DetachCoreAsync` flusht vergeblich und verwirft ihn, `AttachAsync` lädt die alte Datei und löscht auch den Hinweis. `AutoReconnect` tut das ohne Zutun des Nutzers. Bei einer Verbindung im Hintergrund war der Fehler nirgends zu sehen.<br>→ Ungespeichertes ist Arbeit, die verloren ginge: fragen; beim Neuverbinden gilt der Stand im Speicher vor der Datei. | nachgestellt | behoben |

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| GS3 | `UI/State/Shell/ShellState.Tabs`, `Core/Schema/SchemaCache` | **Detailbereich und Verknüpfung gingen verloren, wenn ihre Beziehung beim Wiederherstellen gerade fehlte.** Das trifft vermutete Beziehungen, wenn das Lesen der Spalten mit Schlüsselnamen an der 60-s-Grenze scheitert (das leere Ergebnis kam auch in den Schema-Cache), und die einer Audit-Tabelle, wenn die Vorlage auf der Freigabe nicht antwortet. Mit dem Bereich gingen die eigenen Filterzeilen; das nächste Speichern schrieb es fest.<br>→ Nach einem Fehler die bekannten Spalten behalten; solche Beziehungen warten wie die des C#-Modells. | nachgestellt; wie oft die Grenze greift: Verdacht | behoben |
| GS4 | `Core/IO/AtomicFile`, `HistoryFileStore`, `StatementRunner`, `RecentObjects`, `SettingsSaving` | **Alle Dateien außer Workspaces und Fensterlayout wurden im UI-Thread geschrieben**, samt Erzwingen auf die Platte. Je Statement wird der ganze SQL-Verlauf gelesen, geparst und neu geschrieben, bevor das Ergebnis erscheint; er ist nur nach Anzahl begrenzt, nicht nach Größe.<br>→ Abseits des UI-Threads, in Reihenfolge; Grenze nach Größe. | nachgestellt, gemessen: 300 Statements belegten den UI-Thread 2,2 s | behoben |
| GS5 | `Core/Workspaces/WorkspaceStore`, `WorkspaceManager` | **War eine Workspace-Datei beim Verbinden kurz gesperrt, kam ein leerer „Workspace 1“ statt der eigenen Tabs** und wurde sofort gespeichert; kein zweiter Versuch. Verloren ging nichts.<br>→ Kurz wiederholen, den Ersatz erst bei Benutzung speichern. | nachgestellt | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| GS6 | Ein gelöschter Workspace kam zurück, wenn der Speicherlauf ihn schon als Momentaufnahme hielt; scheiterte das Löschen, war er trotzdem aus der Liste. → Stand erst unmittelbar vor dem Schreiben holen, aus der Liste erst nach dem Löschen. | nachgestellt, enges Fenster | behoben |
| GS7 | Löschen einer Verbindung hörte bei der ersten gesperrten Datei auf: Workspaces, Verlauf und Bedingungen blieben liegen; Kopien `.bad-…` immer. → Jeder Schritt für sich, Reste melden, Kopien mitlöschen. | nachgestellt | behoben |
| GS8 | Bekam eine Umgebung den Haken „Produktion“ später, behielt der SQL-Verlauf die Bind-Werte von vorher. → Beim Schreiben auf Prod alle Einträge ohne Werte. | nachgestellt | behoben |
| GS9 | Ein Eintrag mit `"sql": null` im Verlauf warf nach einem schon ausgeführten Statement. → Beim Lesen bereinigen. | nachgestellt | behoben |
| GS10 | `"queryCodeStyles": null` und eine Wartezeit außerhalb 0–60 in `settings.json` wirkten als Ausnahme beim Rendern bzw. bei jedem Schreiben. → Standard, genannt. | nachgestellt | behoben |
| GS11 | Ein Tab mit `"table": null` nahm der Verbindung alle Workspaces. → Den Tab verwerfen. | nachgestellt | behoben |
| GS12 | PL/SQL-Tabs eines anderen Schemas verschwanden beim Neustart, in der Session blieben sie. → Wie Tabellen über den Namen öffnen. | nachgestellt | behoben |
| GS13 | Eine beim Start kurz gesperrte Zustandsdatei (`connection-groups`, `recent`, `work-clones`, `script-usage`, `windows`) wurde mit leerem Stand überschrieben; so beschrieben in `architecture.md` 1.7, aber nicht als Entscheidung des Nutzers. → Wie eine neuere Datei behalten. | nachgestellt | behoben |

**Beim Umsetzen gefunden, behoben:**
- `updateCheckHours` mit einem riesigen Wert lief im Timer der Update-Prüfung über und hätte die App beendet (am Code).
- Die Schnellsuche verwarf, was getippt wurde, bis die Favoriten gelesen waren.

## Kein Befund

- **Downgrade:** Workspaces und Einstellungen stehen seit jeher auf Version 1. Neue Felder und Tab-Arten verschwinden nach einem Downgrade beim ersten Speichern; Kommentare und Protokolle halten das so fest.
- **Tabellen, die im Schema fehlen,** fallen beim Wiederherstellen still weg (`architecture.md` 1.2).
- **`IDENTIFIED BY` in einem SQL-Tab** steht in der Workspace-Datei (Entscheidung A40, Review 3.31.0).
- **`SaveTabs` serialisiert alle Tabs** bei jeder Änderung: gemessen in R6a, Backlog.

## Lücken in den Tests

Brüche der Invarianten, die beim Lesen kein vorhandener Test bemerkt hätte (aus Namen und einzelnen Fällen erschlossen, keine Mutations-Stichprobe):
- Eine Datei, die nicht erreichbar ist statt zu fehlen, und das Speichern danach; der Start ohne Instanzsperre (GS1).
- Trennen, Neuverbinden, Beenden bei dauerhaft scheiterndem Speichern; der Fehler einer Verbindung im Hintergrund (GS2). `DropLost` und Trennen ohne `SaveTabs` fing schon die Stichprobe des Reviews 3.83.0 nicht (M37, M38).
- Verknüpfung und Detailbereich ohne vermutete Spalten oder ohne Audit-Vorlage (GS3).
- Auf welchem Thread Einstellungen, Verlauf und Favoriten schreiben (GS4).
- Gesperrt statt kaputt bei den Workspaces und Zustandsdateien (GS5, GS13).
- Löschen während eines laufenden Speicherns, gesperrte Dateien beim Löschen (GS6, GS7).
- Null-Einträge und Werte außerhalb des Bereichs (GS9–GS11), PL/SQL-Tab eines fremden Schemas (GS12).

## Ohne Befund geprüft (Auszug)

- `AtomicFile` (auf der Platte vor dem Umbenennen, Abbruch, Aufräumen), `KeepCopy`, UTF-8, Version als Text.
- `ConnectionManager`: Jede Änderung rechnet in der eigenen Sperre aus dem aktuellen Stand.
- `AppSettingsService`: Aufrufer im UI-Thread, kein `Changed`-Handler speichert verschachtelt.
- Nur das Hauptfenster lädt die Dateien der App, eine neu geladene Seite liest nicht erneut.
- `WindowHost`: Reihenfolge und Warten beim Ende; `SessionEnd`, `NativeExit`, `ExitGuard`; Beenden mit Tasten, die der Editor noch nicht gemeldet hat.
- Reparatur von Filtern, Sortierung, Beziehungsfiltern, Verknüpfungen, Zeitreise und Skript-Links aus der Datei.
- Der Entwurf einer neuen Tabelle fehlt in der gespeicherten Liste, die Indizes stimmen.
- Dateinamen sind GUIDs, Skriptpfade laufen über `ScriptPaths`: kein Weg aus dem Datenordner hinaus.

## Anhang – Landkarte (Stand `1caeafba`)

### Dateien

Geschrieben über `AtomicJsonFile`, gelesen über `VersionedJsonFile`, soweit nicht anders gesagt. „Fehlt“ heißt überall leer oder Standard. Je Speicherklasse laufen die Zugriffe nacheinander.

| Datei | Inhalt | Schreiber → Leser | Version | kaputt | neuer | gesperrt |
|---|---|---|---|---|---|---|
| `connections.json` | Verbindungen, Umgebungen, Vorlagen | `ConnectionManager` → Start | 1–3, die kleinste nötige | Fehler, nie überschrieben | ebenso | ebenso |
| `settings.json` | Einstellungen, Tasten | `AppSettingsService` → `App.OnStartup` | 1 | einzelne Werte gerettet, Kopie | Standard, Kopie | Standard; ohne Kopie kein Speichern |
| `workspaces\{id}.json` | Tabs, SQL, Filter, Notizen, Diff | `WorkspaceSaver` → `AttachAsync`, `OpenAheadAsync` | 1 | gemeldet, unberührt | ebenso | gemeldet (GS5) |
| `history\{id}.json` | SQL-Verlauf | `StatementRunner.LogAsync` → `SqlView` | 1 | Kopie, neu | nur anzeigen | nur anzeigen |
| `conditions\{id}.json`, `recent-objects\{id}.json` | SQL-Bedingungen; zuletzt geöffnet | `TabView`; `RecentObjects` | 1 | wie Verlauf | wie Verlauf | wie Verlauf |
| `favorites.json`, `filter-presets.json` | Favoriten; Filter-Vorlagen | `FavoriteService`; `FilterPresetService` | 1 | Fehler, nie überschrieben | ebenso | kein Speichern bis zum nächsten Versuch |
| `comparisons.json` | Vergleiche | `ComparisonStore.UpdateAsync` | 1 | verweigert | verweigert | verweigert |
| `connection-groups.json`, `recent.json`, `work-clones.json`, `script-usage.json`, `windows.json` | Zustand | je eigene Klasse → Start | 1 | leer, wird überschrieben | bleibt | leer, wird überschrieben (GS13) |
| `unfinished-exit.json` | offene Arbeit bei erzwungenem Ende | `SessionEnd` → Start, dann gelöscht | 1 | keine Meldung | gelöscht | keine Meldung |
| `display-columns.json`, `report-exceptions.json` (oft geteilt) | Anzeigespalten; Ausnahmen | `ChangeAsync` (liest vorher neu, eigener Temp-Name) → `CachedFileRead` | eigene | verweigert | nur lesen | verweigert |
| `cache\schema\*.json` | Schema, gesehener Stand | nach jedem Laden → Verbinden | 1, 3 | neu lesen | neu lesen | neu lesen |

### Eintrittspunkte
1. `ShellState.Dirty` (`MarkDirty`, `NotifyChanged`) → `WorkspaceLifecycle.SaveTabs` → `UpdateTabs` → `WorkspaceSaver` nach 1 s, nach einem Fehler nach 30 s
2. Workspace anlegen, schließen, wieder öffnen, löschen, umbenennen, anheften, Notizen, Startpunkt des Diffs
3. Verbinden, Neuverbinden (Nutzer, von selbst), Trennen, Verbindung löschen
4. Beenden: `RequestExitAsync` → `WindowHost.SaveOnEnd` → `OnExit` → `ConnectionHub.DisposeAsync` (erst alle speichern, dann die Sessions, zusammen 5 s); Update und Neustart ebenso; Ende der Windows-Sitzung `SessionEnd`
5. Wiederherstellen: `AttachAsync` → `SyncWorkspaces` → `RestoreTab`; danach schreibt `NotifyChanged` den Stand zurück; `ConfirmLinks` nach dem C#-Modell; `ReopenClosedTab` nur aus dem Speicher
6. Einstellungen: `TrySaveSettingsAsync` und die Aufräumarbeiten in `ConnectionGroups`
7. Je Statement Verlauf, je angewendeter Bedingung und je aktivem Tab eine Datei

### Nicht oder nur in Teilen gelesen
- `ModelCache`, `ModelFile`, `CodeUsageBuilder` nur als Cache eingeordnet; `ScriptLibrary`, `ScriptFiles`, Import und Export gar nicht.
- `ShortcutMap`, `KeyChord`, `CommandLine`, `WorkspaceSessions`, `ColumnPinning`, `ResultPinning` nicht im Einzelnen.
- Die Aufrufer von `MarkDirty` nur als Liste: ob irgendwo einer fehlt, ist nicht geprüft.
- `TableTab`, `ShellState`, `WorkspaceLifecycle` nur in den Teilen zu Speichern und Wiederherstellen.
