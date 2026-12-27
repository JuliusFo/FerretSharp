# R28 Fehler, Tests und Doku nach dem Tiefen-Review des gespeicherten Stands → Release 3.85.0

Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-saved-state.md`) in **einem** Paket, dazu ein Befund aus R26. Branch `wp/r28-review-saved-state`, von einem Agenten gebaut, ohne Rückfragen an den Nutzer.

## Was gebaut wurde

**Datenordner nicht erreichbar (GS1)**
- `VersionedJsonFile` nennt eine Datei nur „fehlt“, wenn das Öffnen selbst „nicht gefunden“ sagt. Alles andere ist „nicht lesbar“. Ebenso `DisplayColumnSource` und `ReportExceptionSource`.
- `JsonFileWriter`: Wer „fehlt“ geladen hat, legt die Datei nur an (`AtomicFile.CreateAsync`). Ist sie inzwischen da, bleibt sie, und die Meldung sagt: FerretSharp neu starten. Gilt für Verbindungen, Einstellungen, Favoriten, Filter-Vorlagen, Vergleiche, Verläufe und die Zustandsdateien.
- `DataFolderStart`: Ohne Datenordner startet die App nicht mehr ohne Sperre, sondern fragt „Erneut versuchen?“; „Nein“ beendet. Einmal wird vorher still wiederholt, weil die Sperrdatei einer gerade endenden Instanz kurz ablehnt.

**Nicht gespeicherte Workspaces (GS2)**
- `WorkspaceManager.Unsaved`: Workspaces, deren letztes Speichern scheiterte. Antwortet das Speichern nach 3 s nicht (`SaveWithinAsync`), zählt alles, was noch nicht auf der Platte ist, auch was sich seitdem geändert hat.
- Trennen, Neuverbinden nach einer Änderung der Verbindung und Beenden speichern zuerst. Was nicht geht, nennt die Frage „Änderungen verwerfen?“ mit „Erneut versuchen“. Die Antwort gilt für den gezeigten Stand; geändert wird neu gefragt.
- `DetachAsync` hält den Stand, `AttachAsync` derselben Verbindung nimmt ihn vor der Datei. Der Versuch alle 30 s läuft dazwischen weiter.
- `AutoReconnect` wartet und versucht alle 2 s zu speichern; Banner und Statusleiste sagen es.
- Die Statusleiste zeigt den Fehler für jede Verbindung des Fensters.
- „Neu verbinden“ im Banner fragt nicht: Es verliert nichts, der Stand bleibt im Speicher.

**Getippter Wert während einer Frage (aus R26, 5)**
- Trennen, Löschen, Neuverbinden nach einer Änderung, Schließen eines Workspaces und die Frage zu einem angehefteten fragen nach der Antwort die Seiten noch einmal (`Leaving.RefusedByTyping`), wie Beenden es schon tat.

**Beziehungen, die gerade fehlen (GS3)**
- Scheitert das Lesen der Spalten mit Schlüsselnamen, bleiben die bekannten; ohne bekannte steht im Schema-Cache „nicht gelesen“ (null) statt „keine“. Dieses null kennt der Cache seit WP-87.
- `SchemaCache.KnowsRelationsLike` sagt, ob eine fehlende Beziehung wirklich weg ist. Verknüpfungen und Detailbereiche über vermutete Beziehungen und Audit-Tabellen warten sonst wie die des C#-Modells. `ConfirmLinks` läuft auch nach dem Neulesen des Schemas und sobald die Audit-Vorlage da ist (`AuditTemplateFound`).

**UI-Thread (GS4)**
- `AtomicJsonFile` und `VersionedJsonFile` arbeiten im Pool, der Verlauf ganz (`HistoryFileStore`). Die Reihenfolge hält `FileGate`, die Sperre des jeweiligen Speichers: Warten, Lesen und Schreiben brauchen den Thread des Aufrufers nicht. `App.OnExit` wartet bis 2 s auf alles, was bis dahin zum Speichern anstand.
- Ein Ergebnis wartet höchstens 1 s auf seinen Eintrag im Verlauf, bei einer hängenden Freigabe nur einmal je Skript.
- Der SQL-Verlauf hält höchstens 5 Millionen Zeichen, das neueste Statement immer.
- Dabei gefunden: Die Schnellsuche setzte ihre Parameter erst nach dem Lesen der Favoriten; bis dahin Getipptes ging verloren.

**Workspace-Dateien (GS5–GS7, GS11, GS12)**
- Gesperrte Dateien werden beim Verbinden bis zu viermal im Abstand von 250 ms neu gelesen. Gewartet wird außerhalb der Sperre, die alle Verbindungen teilen, und auf eine Datei, die gesperrt bleibt, nur einmal. Der Ersatz-Workspace wird erst bei Benutzung gespeichert.
- Löschen läuft zwischen zwei Speicherläufen und nimmt den Workspace erst danach aus der Liste.
- Löschen einer Verbindung geht über gesperrte Dateien hinweg und nennt, was liegen bleibt, auch Kopien `.bad-…` und Workspaces einer neueren Version. Gelöscht werden die nicht.
- Ein Tab ohne Tabelle fällt für sich weg, ein PL/SQL-Tab eines fremden Schemas kommt wieder.

**Verlauf und Einstellungen (GS8–GS10)**
- Auf Prod verlieren beim nächsten Schreiben alle Einträge ihre Bind-Werte, ältere Fehlertexte alles außer dem Code.
- Von Hand geänderte Einträge ohne Statement fallen weg.
- `queryCodeStyles: null`, `lockWaitSeconds` außerhalb 0–60 und `updateCheckHours` über einem Jahr bekommen den Standard. Letzteres war beim Umsetzen gefunden: Der Überlauf im Timer hätte die App beendet (am Code, nicht nachgestellt).

**Zustandsdateien (GS13)**
- `StateFile`: Eine beim Start gesperrte Datei wird vor der nächsten Änderung neu gelesen, bis dahin nichts geschrieben. `architecture.md` 1.7 beschrieb das alte Verhalten, nannte es aber nirgends eine Entscheidung des Nutzers.

## Messungen

Eigenes Messprogramm mit einem Ersatz für den UI-Thread, lokale SSD, Rechner nicht frei von anderer Last. Verlauf mit 500 Einträgen, dann 300 Statements:

| Länge je Eintrag | Datei | UI-Thread belegt vorher | nachher | Dauer gesamt vorher | nachher |
|---|---|---|---|---|---|
| 200 Zeichen | 0,2 MB | 1.845 ms (6,1 ms je Statement) | 8 ms | 2,6 s | 3,6 s |
| 2.000 Zeichen | 1,1 MB | 2.211 ms (7,4 ms) | 7 ms | 3,3 s | 2,6 s |
| 20.000 Zeichen | 9,9 MB, nachher 4,9 MB | 5.311 ms (17,7 ms), längster Halt 159 ms | 10 ms | 7,7 s | 3,9 s |

100 Einstellungen: 202 ms → 4 ms; 100 Tab-Wechsel (zuletzt geöffnet): 169 ms → 1 ms. Die Gesamtdauer schwankt mit der Platte; ein Skript wartet weiter auf jeden Eintrag, nur steht das Fenster nicht mehr.

## Tests

Zu jedem Befund scheitert mindestens ein Test, sobald der Fix zurückgenommen ist (einzeln geprüft), außer den unten genannten Teilen.

## Nicht nachgestellt

- **Echte Freigabe über ein stilles VPN:** nirgends. „Nicht erreichbar“ spielt in den Tests ein Ordner anstelle der Datei und in der App ein fehlendes Laufwerk, „antwortet nicht“ ein angehaltener Fake.
- **An der laufenden App** nicht geprüft (siehe „E2E“): Neuverbinden von selbst samt Banner, Warten beim Beenden (`App.FinishWrites`).
- **Schnellsuche:** kein eigener Test; ohne den Fix scheiterten vorhandene Tests ab und zu.
- **Wie oft die 60-s-Grenze** beim Lesen der Spalten mit Schlüsselnamen greift.

## Bekannte Grenzen

- **GS1:** Verschwindet die Freigabe nach dem Start und ist beim Laden einer später gelesenen Datei weg, sagt Windows für ein fehlendes Netzlaufwerk (`X:`) „nicht gefunden“. Die Liste ist dann leer, überschrieben wird aber nichts.
- **GS2:** Was beim Trennen erst nach der Frage scheitert, geht weiter verloren; dazwischen liegen Millisekunden. Ein Absturz verliert, was nur im Speicher steht.
- **GS2:** Mit ungespeicherten Workspaces hält FerretSharp auch das Ende der Windows-Sitzung auf, wie bei anderer offener Arbeit.
- **GS5:** Bleibt die Datei länger gesperrt, fehlt der Workspace bis zum nächsten Verbinden; einen Knopf „Erneut lesen“ gibt es nicht (Backlog).
- **GS8:** Geändert wird die Datei erst mit dem nächsten Statement auf der Verbindung.
- **Beenden:** Gezählt wird, was beim Speicher schon angekommen ist. Von mehreren Klicks auf Favoriten oder Verbindungen direkt hintereinander warten die späteren vorher in der Oberfläche; schließt das Fenster in genau diesem Moment, fehlen sie.
- **GS13:** Was geändert wurde, solange eine Datei mit Gruppen, Klonen oder Fenstern nicht lesbar war, weicht beim Neulesen ihrem Inhalt.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt

- **GS1:** Ohne beschreibbaren Datenordner startet die App nicht, auch nicht nur lesend. Alternative: starten und nichts speichern.
- **GS2:** „Neu verbinden“ im Banner fragt nicht, weil nichts verloren geht; das automatische Neuverbinden wartet trotzdem. Alternative: auch von selbst verbinden, der Stand bliebe ebenso erhalten.
- **GS2:** 3 s Warten auf das Speichern beim Verlassen.
- **GS4:** höchstens 5 Millionen Zeichen im SQL-Verlauf; ein größerer verliert beim nächsten Statement seine ältesten Einträge. 1 s Warten auf den Verlauf. Alternative: andere Werte.
- **GS5:** viermal 250 ms.
- **GS7:** Kopien `.bad-…` und unlesbare Dateien einer gelöschten Verbindung werden genannt, nicht gelöscht. Alternative: mitlöschen, dann ist der Verlauf auf Prod wirklich weg.
- **GS8:** auch die Fehlertexte älterer Einträge auf den Code gekürzt.

Reste stehen im Backlog („R28“).

## Nachtrag: Code-Review (2026-12-26)

Eigener Reviewer, geprüft `340a73c6..2d4d1944`: 1× S, 3× M, 4× K, alle behoben. Seine Tests sind sinngemäß übernommen; zu jedem Punkt außer 8 scheitert einer ohne den Fix.

- **1, S, behoben:** Hing ein Speichern, zählte nur als ungespeichert, was es gerade schrieb. Ein seitdem geänderter Workspace stand in keiner Frage und war nach „Verwerfen“ weg; hing ein Löschen, kam gar keine Frage. Jetzt zählt alles, was nicht geschrieben ist, auch was sich während der Frage ändert. Ein gelungenes Speichern gilt nicht für einen Workspace, der sich währenddessen geändert hat.
- **2, M, behoben:** Das neue Warten auf die Dateien lag hinter der Frage nach getippten Werten: Was in diesen bis zu 3 s in eine Zelle getippt wurde, fiel weg. Trennen, Neuverbinden nach einer Änderung, Schließen des letzten Workspaces und `AutoReconnect` speichern jetzt zuerst und fragen dann, wie Beenden.
- **3, M, behoben:** Die Pausen für eine gesperrte Workspace-Datei lagen in der gemeinsamen Sperre, zweimal je Verbinden: Sechs Verbindungen brauchten 12,4 s (Messung des Reviewers). Die Session, die im Voraus öffnet, wartet nicht mehr.
- **4, M, behoben:** Von zwei schnellen Änderungen vor dem Beenden ging die letzte verloren, weil ihre Fortsetzung den UI-Thread brauchte, den das Ende blockiert. `FileGate` ersetzt die Sperre in allen Speichern der App. Gewählt statt `ConfigureAwait(false)` an jeder Stelle, damit keine vergessen wird.
- **5, K, behoben:** Endeten zwei Statements zugleich, nahm das erste den Verlaufseintrag des zweiten für seinen und zeigte keinen Verlauf.
- **6, K, behoben:** Ein wartender Eintrag brachte den Verlauf einer gelöschten Verbindung zurück, auch ein später eintreffender. `HistoryFileStore` merkt sich gelöschte Verbindungen bis zum Ende der App.
- **7, K, behoben (vorher schon so):** Ein Workspace-Ordner, der sich nicht auflisten lässt, hieß „keine Workspaces“. Jetzt steht er in den Fehlern.
- **8, K, behoben (vorher schon so):** Workspace-Dateien werden im Pool gelöscht; dafür gibt es keinen eigenen Test.

**Zweiter Durchgang** (derselbe Reviewer, `840f4a9a`, `1c4cc077`, `dc4755c9` auf `e888b2fc`): 1 bis 8 sind weg, kein neues S oder M, 2× K, beide behoben. Diese beiden Korrekturen hat niemand unabhängig geprüft.

- **9, K, behoben (neu durch 6):** Wurde eine Verbindung gelöscht und aus einem noch offenen Dialog in einem anderen Fenster mit derselben Id wieder gespeichert, schrieb sie bis zum Neustart keinen Verlauf. Beim Verbinden gilt sie jetzt wieder als vorhanden (`HistoryFileStore.AllowAsync`).
- **10, K, behoben (zum Teil vorher schon so):** Eine Workspace-Datei, die beim Löschen der Verbindung exklusiv gesperrt war, blieb ohne Meldung liegen. Jetzt wird bis zu 1 s gewartet und eine weiter gesperrte genannt. Wem sie gehört, weiß der Speicher aus diesem Lauf (`WorkspaceStore._owners`); ist es unbekannt, wird sie mit genannt, und die Meldung sagt, dass sie zu einer anderen Verbindung gehören kann.

## Gegenprüfung aller fünf Pakete dieser Nacht (2026-12-26)

Ein frischer Reviewer las `1caeafba..e888b2fc`: die Überschreibfehler, R26, die C#-Reste, R27 und R28 zusammen, dazu die Korrekturen, die noch niemand geprüft hatte. Kein S, 1× M, 4× K, alle hier behoben.

- **1, M, behoben (R26 mit den Überschreibfehlern):** Eine Filter-Vorlage, die auf das C#-Modell wartete, las danach die Zeilen neu, während der Nutzer in eine Zelle tippte; der Text war ohne Meldung weg. Dieselbe Lücke hatte das Laden der Tabellen eines Beziehungsfilters (WP-80, auch bei F5). Beides wartet jetzt auf die Zelle (`TabView.AfterTypingAsync`).
- **2, K, behoben:** Kam eine gelöschte Spalte genau so wieder, zeichnete ein Tab mit ausstehenden Änderungen bis Commit, Rollback oder F5 nur noch.
- **3, K, behoben (R28 mit WP-112):** Während das Trennen auf die Dateien wartet, ließ sich die Verbindung in ein anderes Fenster verschieben oder ihr Fenster schließen; die Frage kam dann im alten. Bis dahin bleibt sie jetzt, wo sie ist, mit Meldung.
- **4, K, behoben:** Der CHANGELOG nannte zwei Fehler, die nie ausgeliefert waren.
- **5, K, behoben (C#-Reste):** Welche Konfiguration zum Kontext gehört, dauerte im ungünstigen Fall mit 1.700 Entities 8,2 s (425: 0,5 s; Messung des Reviewers). Basisklassen und globale `using` werden je Suchlauf einmal bestimmt.

**Letzter Durchgang** über diese Korrekturen, 9, 10 und die letzten vier von R27 (`e888b2fc..5cb2bccf`): kein Fund von S oder M in der App; ein vorhandener Test hing durch 3 in jedem zweiten bis dritten Lauf. Dazu 4× K, alles behoben, danach hat niemand mehr unabhängig geprüft: Spaltenköpfe blieben alt, wenn die Spalte während der Eingabe zurückkam; das Fenster, das eine Verbindung eines anderen trennt, ließ sich dabei schließen; zu 5 war nur die Hälfte der Zeit weg (1.700 Entities: 4 s), die globalen `using` waren der Rest – nach der Korrektur nicht mehr gemessen; eine schon geschlossene Tab-Ansicht setzte ihren Filter noch.

**Grenze:** Eine Vorlage wartet nur auf das C#-Modell, nicht auf vermutete Beziehungen, die noch nicht gelesen sind. Sie geht dann mit Hinweis aus.

## E2E (2026-12-26)

Vom Koordinator in der App geprüft, auf dem Stand vor den Korrekturen des Code-Reviews:

- **Workspace-Datei von einem anderen Programm gesperrt:** „Workspace nicht gespeichert“ in der Statusleiste. „Trennen“ fragt nach 0,1 s und nennt den Grund. „Erneut versuchen“ speichert und trennt. War die Datei wieder frei, wurde der Text von selbst gespeichert.
- **Start mit einem Datenordner auf einem Laufwerk, das es nicht gibt:** Die Frage kommt, „Ja“ fragt erneut. Als das Laufwerk da war, startete die App, `connections.json` war unverändert.
- **Beenden mit gesperrter Workspace-Datei** (nach den Korrekturen 1 bis 8, `e888b2fc`): Nach 0,1 s kommt die Frage mit Workspace und Grund, „Erneut versuchen“ fragt wieder, solange die Datei gesperrt ist. Danach wurde gespeichert und die App beendet, der Text stand in der Datei.
- **Nicht geprüft:** eine echte Freigabe, Neuverbinden von selbst, die Korrekturen 9 und 10.
