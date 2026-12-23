# R15 Fehler, Struktur, Tests und Doku nach dem Gesamt-Review 3.83.0
Teil A bis D des Gesamt-Reviews (`docs/reviews/review-3.83.0.md`) in **einem** Paket. Der Nutzer hat Auswahl und Lösungen an Claude übergeben (2026-12-22: „überlegen was die beste Lösung wäre und diese dann umsetzen“, ohne Aufsicht bis zum Merge). Was unten als Entscheidung steht, ist deshalb **von Claude im Auftrag entschieden** und nicht im Einzelnen vom Nutzer bestätigt. Branch `wp/r15-review-3.83` mit dem Review vorne, 2026-12-22/23, gebaut in einer Session.

## Offene Fragen an den Nutzer
1. **A20:** `ALTER FLASHBACK ARCHIVE … PURGE` und `DROP FLASHBACK ARCHIVE` stehen jetzt in der Liste „nie ausführen“ (Vorschlag, `ddl.md`).
2. **A14:** Obergrenze 2.000 Verbindungen je Importdatei (Wert: Vorschlag).

**Beantwortet (2026-12-23), D1:** Der frühere Beispielname für vermutete Beziehungen war erfunden, kein Name aus der Kundendatenbank. Release-Text von 3.81.0 und Git-Historie bleiben, wie sie sind; im Repo steht weiter `LAGER`.

## Teil A – Fehler und Sicherheit
**Text aus der Datenbank (A1, A2, A16, A22, A23, A31, A32)**
- **A1:** `CSharpCode.Comment` ist die einzige Stelle für `//` mit fremdem Text (auch U+0085, U+2028, U+2029). `WorkspaceEditing.DescribePending` nimmt `SqlComment.Of`.
- **A2:** `SqlRedaction.Redact` maskiert die Liste nach dem Komma, dazu Kommentare und, außer bei Abfragen, Literale: ab `IDENTIFIED BY` bis zum Ende, samt den mit `||` angehängten bis zum `;`. Abfragen behalten ihre Literale, der Verlauf führt sie wieder aus.
- **A16, A31:** `MarkdownText` (`Cell`, `Code`, `Plain`) ersetzt drei Regeln.
- **A32:** `ModelFileCheck` lehnt nur Zeichen ab, die die Schreibrichtung drehen, und Zeilentrenner – nicht alle unsichtbaren: ein Emoji in einem `[Display]`-Namen hätte sonst die ganze Modelldatei gesperrt.

**Werte (A3, A4, A5, A21)**
- **A3:** `DateRange` hat am letzten Tag kein Ende (`Before`, `Any`, `None`); SQL und LINQ folgen gemeinsam. Als Parameter geht der Tag nicht, ein anderer Wert bräuchte ein Ende.
- **A4:** `RowChange.Store` nimmt die ganze gelesene Zeile. Ein LOB kommt als Vorschau zurück; der bekannte ganze Wert bleibt die Referenz, solange beides passt – sonst gälte eine Änderung hinter der Vorschau als keine.
- **A5, gemessen** (Oracle 23, Treiber 23.26): `0001-01-01 00:00 +01:00` und Daten vor Christus werfen in `GetValue`; der Text des Treibers hat zweistellige Jahre, deshalb baut `OutOfRangeText` ihn aus den Teilen (das Jahr 0 des Treibers ist das Jahr 1). Von `9999-12-31 23:59:59 -05:00` gibt der Treiber gar nichts her, dann steht der Typ da. **Nicht bestätigt:** Offsets mit Sekunden – der Treiber schneidet sie ab, sie lesen sich normal.

**Zustand (A6–A10, A25–A28)**
- **A7:** `AppWork.BeginRun` statt eines weiteren `WorkKind`: `TryBegin` hätte Commit und Rollback neben einem SELECT gesperrt.
- **A8:** `ConfirmStopExports` für alle Wege, die Sessions schließen (`Leaving.EndsSessions`). „Tabs schließen“ fragt nicht, der Export läuft ohne sie weiter.
- **A9:** Das Feld einer neuen Variablen ist sofort da, der Typ folgt. Der Lauf wartet nur, wenn der Typ einer leeren Variablen fehlt – sichtbar, abbrechbar, beim Lesen höchstens 5 s (nach dem Branch-Review auch für ausgefüllte Variablen, siehe dort). Der erste Entwurf wartete gar nicht und hätte die Variable als leeren Text (NULL) geschickt; das fiel im eigenen Test auf.
- **A10:** Der Doppelklick ist im Test nachgestellt (zwei Antworten auf dieselbe Frage), nicht mit der Maus.

**Fenster und Host (A11–A13, A15, A18; B2)**
- **A11:** Kein Formular ohne Dock (`IFormTab.InBar`).
- **A12:** `ShellState.WorkspaceFor` an allen Aufrufern von `OpenTable`.
- **A13:** `App.StopTakingStarts` schließt die Link-Pipe zuerst, `SecondStart` wartet auf Ende oder Fenster (20 s). Der zweite Start übernimmt dann, mit seinem Link.
- **A18:** `ConnectionStateTag` für Umschalter, Seite und Menü.

**Übrige:** A14 (`ImportLimits.MaxConnections`, Abgleich über `OracleAddress.Identity`), A15, A17, A19, A20, A24 (`SqlFormat.IsNestedSoundly`), A29, A30, A33 wie vorgeschlagen.

## Teil B – Struktur
B1 bis B3 umgesetzt; `ArchitectureTests` findet zwei `<summary>` hintereinander. Von den nur in Tests benutzten Mitgliedern sind `ConnectionGroups.All` und `ShellState.OpenScript` weg (dessen Tests prüften den Weg, den 3.75.0 A16 abgeschafft hatte); `QueryDesignEditor.Select`, `ListSelection.Clear`/`Count`, `SqlScript.Terminated` und `ShortcutMap.HasYielded` bleiben als Beobachtungspunkte. B4 und B5 stehen im Backlog.

## Teil C – Tests
- **C1:** Die Entscheidung bleibt in der Ansicht, geprüft mit bUnit (`SqlViewScriptFileTests`) statt einer neuen State-Klasse: Sie hängt am Text des Editors.
- **C4:** nachgeholt sind die Namens-Marken und R12 B12; R12 A6, R11 A13 und die Gruppe im `QueryNodeEditor` stehen im Backlog.
- **C6:** `LinqConsoleHost` wartet auf das Ende der Fehlerausgabe (2 s). Die Ursache hatte das Review nachgestellt.
- **C9:** `LEVEL <= 60` statt 100.
- C2, C3, C5, C7, C8, C10 bis C18 wie vorgeschlagen.

### Gegenproben
41 Brüche in den Korrekturen (13 davon nach dem Branch-Review) und den neuen Tests, je einer in einer eigenen Kopie; ein Test fängt jeden. Zwei fing zuerst keiner (der ganze Wert eines LOB beim erneuten Lesen, der zweite Klick in der Bestätigung), dafür kamen Fälle dazu.

## Teil D – Doku
D1 bis D3, D5 bis D10, D12, D13 umgesetzt. `DocsTests` prüft jetzt, dass ein Protokoll sein Release im Kopf nennt; 30 ältere Köpfe sind ergänzt. D4 (Regeln kürzen) und D11 (Bilder) stehen im Backlog.

## Prüfung
`dotnet build -warnaserror` ohne Warnungen; Core.Tests 4659 (4 übersprungen), UI.Tests 1960, Integration.Tests 479, alle grün, die Unit-Tests auch unter Linux. Vorher 4591, 1918, 478.

**E2E** (eigene Testinstanz und Container `ferret-r15`, beide danach entfernt, Bedienung über CDP und Fensternachrichten; das Passwort lag nur für den Lauf in der App):
- **A5:** Tabelle mit `0001-01-01 00:00 +01:00` und `31.12.9999` öffnet und zeigt beide Werte.
- **A11, B2:** Tab in eigenem Fenster ohne „Formular“, Hauptfenster und Tab-Fenster starten über `HostPage`.
- **A13:** Datenbank angehalten, Fenster geschlossen (nach 68 ms weg, der Prozess lief noch rund 10 s), sofort neu gestartet: Der zweite Start wartet und öffnet sich dann. Bei laufender Instanz endet er nach 0,2 s, das Hauptfenster kommt nach vorn.
- Nicht im E2E: Export-Frage, Editor während des Rollbacks, LOB-Dialog, Verschieben bei laufender Abfrage (alle mit bUnit bzw. State-Tests), Einfügen in Excel (A23), das Kunden-VPN.

## Nachtrag: Code-Review
Eigener Reviewer über den ganzen Branch, 1 × S, 3 × M, 5 × K. Alle neun bestätigt und behoben, dazu zwei Funde von vorher:
1. **S, Rückschritt durch A9:** Eine Taste im Editor, während der Lauf auf den Typ wartete, begann das Lesen neu; der Lauf hielt das für das Ende und schickte die Variable als NULL. `TypesKnownAsync` liest die Typen jetzt selbst, zu den Statements des Laufs (Endfassung nach dem zweiten Durchgang).
2. **M, Rückschritt durch A9:** Ein Wert, der vor dem Typ eingetragen war, blieb Text (`CHAR` ohne Auffüllung, Datum im Format der Session). Er bekommt den Typ und behält den Wert; ein selbst gewählter Typ bleibt.
3. **M, Rückschritt durch A2:** Ein vergessenes Hochkomma schachtelt zwei `IDENTIFIED BY`, `Redact` warf im Log und im Fehlerdialog. Verschachtelte Stellen gelten als eine.
4. **M:** Der Ausdruck für `IDENTIFIED /* */ BY` lief exponentiell (24 Kommentare 1,2 s). Jetzt atomar.
5. **K:** „Als LINQ“ warf bei `01.01.0001` für eine `DateTimeOffset`-Property.
6. **K:** Beide Wartezeiten teilen sich die 5 s; läuft eine Abfrage danach mit einer leeren Variablen, nennt der Hinweis sie.
7. **K:** Die übrigen Zeiten gehen über `TimeText`, ein Test in `ArchitectureTests` hält es fest.
8. **K:** `FilterPresetService.RenameAsync` prüft den Namen erst, wenn die Änderung an der Reihe ist.
9. **K, Verdacht:** Endet die alte Instanz zwischen Sperre und Nachsehen, versucht `InstanceLock` es noch einmal, statt ohne Sperre zu starten. Nicht nachgestellt (Mikrosekunden).

**Zweiter Durchgang:** ein S, zwei K, alle behoben.
- **S:** Die erste Fassung zu Nr. 1 wartete auf das neueste Lesen, und das kennt nur den Text im Editor. Hieß die Variable dort inzwischen anders oder war die Zeile auskommentiert, schrieb das alte Statement weiter mit NULL. Der Lauf hält jetzt beim Start fest, welche Typen fehlen, und liest sie zu seinen eigenen Statements.
- Dabei miterledigt (vorher schon da): Ließ sich die Tabelle nicht lesen, galt das als „kein Typ bekannt“. Ein Skript, das schreibt, läuft dann nicht und sagt es.
- **K:** Endet das Lesen mit der Session, gilt das nicht mehr als abgelaufene Frist.
- **K:** Nach einem vergessenen Hochkomma blieb ein zweites Passwort stehen, das selbst in Hochkommas steht.

**Dritter Durchgang:** nur noch ein K, behoben: Eine nicht lesbare Tabelle las der Editor mit jeder Tipp-Pause neu (jetzt wie in WP-108 erst nach einem Erfolg, ein Lauf fragt immer). Dazu ein Fall von vorher: Ohne geladenes Schema bleibt der Typ offen, statt endgültig Text zu sein.

**Von vorher:** Ein LOB, zweimal geschrieben und zweimal zurückgenommen, geriet mit sich selbst in Konflikt (`SetLoaded`). `DetailPaneViewTests.One_reload_of_several_tabs_reads_the_pane_once` zählte Aufrufe neben dem Renderer und fiel einmal um; er zählt jetzt auf dessen Thread. Nicht geändert: `OracleAddress.Parse` nimmt im Descriptor jeden Port, die Prüfung vor dem Verbinden lehnt ihn ab.
