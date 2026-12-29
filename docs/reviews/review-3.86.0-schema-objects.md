# Tiefen-Review Schemaobjekte und Schema-Verlauf 3.86.0 (2026-12-29)

Auftrag des Nutzers (2026-12-28, über die Session des Gesamt-Reviews): zwei Tiefen-Reviews im Auto-Modus, zuerst `connection-sessions` (R37, PR 328), danach `schema-objects`. Zuletzt gelesen wurde der Ablauf am 2026-12-27 ([3.84.0](review-3.84.0-schema-objects.md)), also vor WP-120. Schwerpunkt deshalb: Schema-Verlauf und Hintergrundprüfung (`ObjectStamps`, `SchemaHistoryStore`, `OwnDdl`/`OwnChanges`, `SchemaWatch`, `SchemaHistoryView`, `SchemaHistoryDialog`).

Zuerst entstand eine **Landkarte** (Anhang): 15 Eintrittspunkte, rund 10.000 Zeilen. Dann lasen vier parallele Agenten nach Blickwinkel auf `568e1536` (3.86.0 plus R36):
- **OD** – Daten, mit Messungen in einem eigenen Container
- **OS** – Zustand und Wettläufe
- **OG** – Schutz, Sicherheit und Last
- **OT** – Tests, mit einer Mutations-Stichprobe in eigenen Worktrees

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Gemessen** = das Verhalten von Oracle im Container (23.26) geprüft. **Nachgeprüft** = von Hand im Code bestätigt. **Verdacht** = plausibel, nicht belegt. Was R37 (PR 328) schon behebt, fehlt hier.

**Stand:** umgesetzt als R38 im Auto-Modus (Branch `wp/r38-review-schema-objects`, Protokoll `docs/work-packages/r38-review-schema-objects.md`). Was ohne den Nutzer entschieden wurde und was offen blieb, steht am Ende.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

Grenzen und Invarianten sind ein Vorschlag, der Nutzer hat sie nicht bestätigt (`flows.md`).

| # | Invariante | Ergebnis |
|---|---|---|
| 1 | Die Listen zeigen jedes sichtbare Objekt einmal, richtig benannt; Verdecktes sieht nie wie „keine“ aus | Explorer und Ansichten: hält. Im Verlauf nicht: A1 |
| 2 | Beziehungen und Schlüssel im Cache sind die der Datenbank | hält |
| 3 | Jede Antwort gehört zu ihrer Verbindung, ihrem Objekt und zur jüngsten Frage | hält bis auf A5 |
| 4 | Was die Ansichten über Rechte und Synonyme sagen, stimmt; es läuft genau das Bestätigte | hält; Rand A23 |
| 5 | „Seit deinem letzten Besuch“ meldet jede Änderung einmal und nichts anderes | hält nicht: A2, A3, A4; Rand A7–A11, A14, A15, A18 |
| 6 | Die Suche findet ein Objekt unter jedem Namen, der dafür gezeigt wird | hält; Rand A16 (Suche im Verlauf) |
| 7 | Fremder Text erreicht SQL nur als Bind oder gequotet, die Seite nur als Text; eine kaputte Datei gilt als keine | hält; nach dem Löschen einer Verbindung bleiben Reste: A12, A13 |
| 8 | Tausende Objekte halten die Oberfläche nicht auf und wachsen nicht unbegrenzt | Lücke: A6; Rand A19–A22 |

## Ohne Befund geprüft (Auszug)

- **Stempel:** Schlüssel ist Name und Art, Package und Body, MView und Container, Tabelle und gleichnamiger Trigger sind getrennt. Die Zeit wird nur auf Ungleichheit verglichen, Zeitumstellung und eine verstellte Uhr schaden nicht. Keine oder eine leere Antwort heißt „nicht bekannt“.
- **Eigenes DDL:** gequotete Namen, Owner, `IF EXISTS`, Kommentare, `CREATE TABLE AS`, `COMMENT ON`, `RENAME`, Spalten und Constraints umbenennen, Indizes, MViews und ihre Logs; `DROP` und `CREATE` derselben Tabelle zwischen zwei Prüfungen; DDL vor, während und nach einer Prüfung.
- **Dialog oder ✕ während einer Prüfung:** Was nach dem gezeigten Bericht gefunden wurde, bleibt neu.
- **Absturz zwischen den Schreibvorgängen:** schlimmstenfalls ein doppelter Eintrag. Kaputte Verlaufsdatei: Kopie; neuere: nie überschrieben.
- **Neuverbinden mitten in einer Prüfung, Trennen und Verbindungswechsel mit offenem Dialog, „Schema neu laden“ gegen die Hintergrundprüfung, zweite Instanz** (`InstanceLock`).
- **Schemaweg** (GRANT, REVOKE, Synonym, View): genau das Bestätigte, dreifach gesperrt, Rollback nur des Gezeigten, nie `OR REPLACE`, Prod über `IsProduction`.
- **Sicherheit, Quelle bis Senke:** Namen aus dem Dictionary gehen als Bind in SQL und gequotet ins DDL, Kommentare, Defaults, Check-Texte und Quelltext nur als Text auf die Seite; ins Log kommen Verbindungsname, Zahlen und auf Prod nur der Fehlercode; die Dateien im Cache-Ordner und der Verlauf erreichen nie SQL, geöffnet wird nur, was das Dictionary kennt; Agenten erreichen Verlauf und gelesene Stände nicht.
- **R29:** Rechte und Synonyme während eines Laufs, Quelltextsuche, Schnellsuche, geteilte Lesungen.

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, „Dienst“ = `UI/State/Schema/SinceLastVisitService.cs`.

### Schwer

Keine.

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | OD1 | `Core/Compare/SchemaChanges.cs:47, 84` | **Weniger Rechte erscheinen als gelöschte Objekte, mehr Rechte als neue.** Verliert der Login auf Prod (nur SELECT-Grants, wie empfohlen) das Recht an einer Tabelle, melden Chip und Verlauf „entfernt“, und der Eintrag bleibt. Die Struktur weiß, dass sie nur einen Teil sieht (`SchemaSnapshot.Partial`), der Schema-Vergleich sagt es dazu, der Verlauf nicht.<br>Vorschlag: bei teilweiser Sicht „entfernt oder nicht mehr sichtbar“ und „neu oder jetzt sichtbar“; wechselt die Sicht selbst, neu ansetzen statt vergleichen. | nachgeprüft; Sicht über Grants aus dem View-Text gelesen |
| A2 | OS1 | Dienst `:467-483, 503-509`; `StatementRunner.cs:259, 263` | **Eigenes DDL gilt nur für die Verbindung, über die es lief.** Zeigen zwei Verbindungen auf dasselbe Schema, etwa Eigentümer und Lese-User, meldet die zweite es als fremde Änderung – gegen die Entscheidung vom 2026-12-28.<br>Vorschlag: je Datenbank merken, mit aufgelöstem Owner. | nachgeprüft |
| A3 | OD2 | `Core/Compare/OwnDdl.cs:155` | **Eigenes DDL am Schlüssel zählt bei jeder Kindtabelle als fremd.** `RENAME COLUMN` der Schlüsselspalte ändert den Text jedes Fremdschlüssels darauf, `DISABLE PRIMARY KEY CASCADE` ihren Status; bei einer zentralen Tabelle sind das Dutzende Änderungen im Chip.<br>Vorschlag: Fremdschlüssel herausrechnen, die sich nur darin unterscheiden. | gemessen |
| A4 | OS2, OS5, OS6 | Dienst `:352, 799, 833-845` | **Einträge des C#-Modells gehen unter oder bleiben stehen.** Wer den Hinweis ansieht, bevor das Modell geladen ist, erfährt von neuen Einträgen nichts. Behobenes zählt bis zum Neuverbinden weiter, weil nach dem ersten Laden niemand mehr zuhört; was verschwand und wiederkommt, fehlt. Umgekehrt nimmt eigenes DDL einen angesehenen, noch nicht ausgeblendeten Hinweis weg.<br>Vorschlag: am Modell dranbleiben; ein angesehener Bericht weicht nur neuen Änderungen. | nachgeprüft |
| A5 | OS3 | `UI/Components/PlSql/PlSqlTabView.razor:94-173` | **Ein offener PL/SQL-Tab folgt weder eigenem DDL noch „Schema neu laden“.** Nach `CREATE OR REPLACE TRIGGER` im SQL-Editor zeigt der Tab alten Quelltext, alte Fehler und alten Status ohne Hinweis; `docs/features.md` verspricht das Gegenteil. Ebenso die Listen der Synonyme und Rechte eines Schemas.<br>Vorschlag: neu lesen, wenn das Schema seit dem letzten Lesen neu geladen wurde, verborgen erst beim Zeigen. | nachgeprüft |
| A6 | OG1 | `Core/Compare/SchemaHistory.cs:33-41, 81`; `SchemaChangeList.razor:13, 32, 103`; `SchemaHistoryDialog.razor:88, 119, 164` | **Die Grenzen des Verlaufs zählen Objekte, nie die Zeilen darunter.** Wird ein Schema nachts neu eingespielt, entstehen Einträge mit 1.000 Objekten und je vielen Zeilen; die Datei wächst rechnerisch auf 44 bis 102 MB, wird mit jedem Eintrag ganz geschrieben und bei jedem Öffnen gelesen, und jede Taste der Suche zeichnet Zehntausende Zeilen.<br>Vorschlag: Zeilen mitzählen, je Objekt begrenzen, die Seite nach Zeilen begrenzen. | nachgeprüft, Größen gerechnet |

### Klein

| # | IDs | Befund |
|---|---|---|
| A7 | OS4 | `StatementRunner.cs:248-257`: DDL mit offenem Ausgang (Verbindung weg, abgebrochen) wird nicht als eigenes notiert. → Auch dann notieren; markiert wird nur, was sich wirklich geändert hat. |
| A8 | OD4 | `OwnDdl.cs:90`: `ALTER TRIGGER … RENAME TO` nennt nur den alten Namen, der neue zählt als fremd. Gemessen. |
| A9 | OD5 | `OwnDdl.cs:183`: Die eigene Reparatur einer ungültig gewordenen View zählt als Neuigkeit. → Den Status einer View beim Übernehmen nicht vergleichen, wenn sie jetzt gültig ist. |
| A10 | OS8 | Dienst `:469`: Solange „Änderungen seit …“ aus ist, wird eigenes DDL nicht notiert; wieder eingeschaltet, zählt es als fremdes. → Immer notieren. Ohne Hintergrundprüfung wirkt das Einschalten erst beim nächsten Verbinden. → Im Hinweistext sagen. |
| A11 | OS7 | Dienst `:299-309, 518`: Ein Eintrag, den die gesperrte Verlaufsdatei nicht nahm, wird erst mit der nächsten Änderung nachgeholt. → Bei jeder Prüfung versuchen. |
| A12 | OG2 | `Core/Schema/SchemaStateStore.cs:201`: Hält ein Programm eine der drei Cache-Dateien beim Löschen der Verbindung, bleibt sie ohne Hinweis liegen. → Nennen wie die anderen Dateien. |
| A13 | OG3 | `Core/Workspaces/HistoryFileStore.cs:57`: Eine Prüfung, die das Löschen überlebt, hebt ihren Eintrag für später auf und schreibt ihn, falls die Verbindung wieder gespeichert wird. → Für eine gelöschte Verbindung gibt es nichts aufzuheben. |
| A14 | OD3 | `SchemaChanges.cs:61`: Ein gelöschter Package-Body wird nie gemeldet, auch nicht indirekt: Spezifikation und Aufrufer bleiben gültig. Gemessen. Siehe „Offen“. |
| A15 | OD6 | `UI/State/Schema/SchemaHistoryView.cs:26`: Wiederholte gleiche Änderungen (ungültig, gültig, ungültig) stehen im Verlauf gar nicht, solange sie oben unter „neu“ stehen. → Nur ausblenden, was genau einmal vorkommt. |
| A16 | OD7 | `SchemaHistoryView.cs:40`: Die Suche sagt „Nichts gefunden“, auch wenn ein Eintrag Änderungen weggelassen hat. → Sagen, dass Einträge unvollständig sind. |
| A17 | OD8 | `Core/Compare/SinceLastVisitRows.cs:41`: „geändert“ ohne zu sagen, was: Tabelle partitioniert, Tabelle durch View ersetzt, Name nur anders geschrieben. → Eine Zeile mit vorher und nachher. |
| A18 | OD9 | `Core/Oracle/OracleSchemaReader.Snapshot.cs:116, 169`: Wird eine Tabelle gelöscht, während die Struktur gelesen wird, steht „alle Spalten entfernt“ im Verlauf. → Eine Tabelle ohne jede Spalte als weg behandeln. |
| A19 | OG4 | Dienst `:189, 214, 518`: Jedes Neuverbinden schreibt die ganze gelesene Struktur (6 bis 46 MB), auch wenn nichts anders ist. → Nur bei einer Änderung; berechnete Eigenschaften nicht mitschreiben. |
| A20 | OG5, OS | `SchemaHistoryDialog.razor:155-183`: Der Dialog liest die Datei beim Öffnen zweimal und bei jeder Meldung irgendeiner Verbindung neu; Suche und Filter rechnen bei jedem Zeichnen. → Ergebnis merken, nur die eigene Verbindung hören. |
| A21 | OG6 | `UI/Components/Schema/SynonymListView.razor:62`: zeichnet alle Zeilen, anders als die Liste der Rechte seit R29. → `Virtualize`. |
| A22 | OG7 | Dienst `:294`: Scheitert das Lesen der Struktur an der Grenze von 5 min, wird es alle 30 min ohne Ende wiederholt. → Abstand nach jedem Fehlschlag verdoppeln. Eintreten Verdacht. |
| A23 | OG, OS9 | `SynonymsView.razor:32`: Der Hinweis nach ORA-01031 nimmt den Entwurf von jetzt statt den, der lief. Dienst `:874`: Der gesehene Stand kann unter der Adresse des vorigen Eintrags geschrieben werden (sehr schmales Fenster). |
| A24 | OT10 | Dienst `:733`: Wird ein Bericht eines früheren Verbindens weggeklickt, gilt alles Jetzige als gesehen. → Dann nichts tun. Nachgestellt; an der Oberfläche nur in einem winzigen Fenster. |

## Teil B – Struktur und Wiederverwendung

Kein eigener Vorschlag. `SinceLastVisitService` hat 963 Zeilen und vier Zuständigkeiten (prüfen, eigenes DDL, Bericht, Modell); das eigene DDL bekommt mit A2 eine eigene Klasse.

## Teil C – Tests

Mutations-Stichprobe: 87 Brüche (74 im Schema-Verlauf und seiner Umgebung), je gegen Core.Tests (6307) und UI.Tests (2890). **11 gefangen, 76 nicht**, 5 davon unschädlich, einer zeigt A24. Für 70 gibt es einen Probetest, grün auf dem heutigen Code, einzeln rot mit dem Bruch.

| # | IDs | Befund |
|---|---|---|
| C1 | OT1 | **M** Gewechseltes Schema oder Verbinden: Eine späte Prüfung ersetzt den Bericht des neuen Verbindens. Schließt den Punkt aus dem Review 3.86.0, C9. |
| C2 | OT2 | **M** „Nicht bekannt“ sieht aus wie „nichts bewegt“; zwei Brüche verlieren eine Änderung für immer. |
| C3 | OT3 | **M** Eigen oder fremd: elf Stellen, an denen Fremdes als eigen gilt oder umgekehrt. |
| C4 | OT4 | **M** `SchemaWatch.NextDue` (C9). |
| C5 | OT5 | **M** Verlaufs- und Standdateien: Reihenfolge, Grenzen, kaputte Einträge (C9). |
| C6 | OT6 | **K** Was der Verlauf sagt: `Older` (C9), Suche, Zeitraum, Schreibweise. |
| C7 | OT7 | **M** Dialog und Statusleiste: 13 Brüche, keiner bemerkt. |
| C8 | OT8 | **M** Verdrahtung: Der Weg „DDL lief → eigene Änderung“ war für jedes gelungene Statement ungeprüft, ebenso Löschen und Wiederzulassen der Dateien. |
| C9 | OT9 | **K** Rest aus R29: Synonyme, Suche, Markierung, verdeckter Status. |
| C10 | – | Regressionstests für die behobenen Befunde aus Teil A. |
| C11 | OT | Wacklig unter Last: `SchemaChangeRunTests.A_run_cancelled_by_closing_the_tab_is_said`. Schwach: vier Tests, die nur die Hälfte prüfen. |

### Überflüssig

`SinceLastVisitServiceTests.Switched_off_it_reads_nothing` (`Switched_on_later_an_open_connection_gets_its_turn` fängt denselben Bruch, nach Übernahme von „keine Session geöffnet“) und `Within_a_column_rank_the_better_table_comes_first` (geht im neuen Test auf). Beide je mit Gegenprobe. `A_report_looked_at_stays_until_it_is_dismissed` hält einen Review-Befund fest und bleibt.

### Mutations-Stichprobe

SV=`SinceLastVisitService`. „–“ = kein Test. Zeilen vom Stand `568e1536`.

| Nr. | Ort | Bruch | Gefangen von |
|---|---|---|---|
| S01 | SV:124 | `CheckAsync` ohne Schemavergleich | – C1 |
| S02 | SV:243 | `CheckAgainAsync` ohne Schemavergleich | – C1 |
| S03 | SV:261 | Eintrag eines anderen Verbindens gilt | – unschädlich |
| S04 | SV:324 | Prüfung nach dem Lesen der PL/SQL-Objekte weg | – C1 |
| S05 | SV:658 | Prüfung am Ende von `ReadAsync` weg | – unschädlich |
| S06 | SV:149 | `Agree` nicht gefragt | `A_check_that_makes_up_for_a_failed_one…`, `A_trigger_changed_here…` |
| S07 | SV:158 | Stempel behalten, obwohl die Liste nicht lesbar war | – C2 |
| S08 | SV:216 | übernommene eigene Änderung nicht gespeichert | – C3 |
| S09 | SV:190 | `structureChecked = false` weg | – C3 |
| S10 | SV:225 | `Moved` ohne `MayRead` fällig | – C4 |
| S11 | SV:268 | Nachholen ohne `MayRead` | `The_watch_asks_one_connection_at_a_time` |
| S12 | SV:287 | leere Antwort gilt als „unverändert“ | – C2 |
| S13 | SV:293 | ohne alte Stempel nicht gelesen | – C2 |
| S14 | SV:305 | eigenes DDL bei „unverändert“ nicht vergessen | – C3 |
| S15 | SV:348 | Vergleich mit geändertem Stand | – nicht nachstellbar |
| S16 | SV:397 | DDL nach Beginn der Prüfung mit vergessen | – C3 |
| S17 | SV:532 | wartende Einträge hinter dem neuen | – C5 |
| S18 | SV:543 | `IOException` des Verlaufs nicht gefangen | – C5 |
| S19 | SV:563 | Wartende in falscher Reihenfolge | – C5 |
| S20 | SV:645 | Struktur eines anderen Schemas verglichen | – C1 |
| S21 | SV:733 | Bericht eines früheren Verbindens zählt | – A24 |
| S22 | SV:839 | Modelleinträge in angesehenem Bericht | – C7 |
| S23 | SV:509 | DDL ohne Owner gilt dem gezeigten Schema | – C3 |
| S24 | SV:951 | erste Prüfung in `WatchConnection` weg | – C1 |
| S25 | SV:786 | `Forget` meldet nichts | – C7 |
| W01–W03 | `SchemaWatch.NextDue` | ohne `Lost`, ohne `IsFromCache`, Reihenfolge umgekehrt | – C4 |
| O01 | `ObjectStamps.Compare` | leere neue Liste zählt | – C2 |
| D01–D07 | `OwnDdl.cs:124-194` | Login, Index, Schlüssel, Fremdschlüssel, Schreibweise, ungültiger Trigger, nicht Angesehenes | – C3 |
| C01, C02 | `SchemaChanges.cs:100, 108` | verdeckter Status gilt als gültig; `BodyStatus` fehlt | – C6 |
| C03 | `SinceLastVisitRows.cs:48` | alter Name statt des jetzigen | – C6 |
| G01–G03 | `SchemaHistory.cs:75, 44, 98` | 500 Einträge, `Before` kürzen, PL/SQL bereinigen | – C5 |
| F01 | `HistoryFileStore.AllowAsync` | gibt nicht frei | `A_deleted_connection_saved_again_keeps_a_history` |
| T01 | `ReadLastAsync` | Owner nicht geprüft | `The_structure_read_last_comes_back_with_its_stamps` |
| T02–T04 | `SchemaStateStore.cs:143, 188, 156` | Stempel ohne Namen, ältere Version, doppeltes Objekt | – C5 |
| Y01 | `Older` | `To <= Since` weg | `What_is_shown_as_new_is_not_listed_twice` |
| Y02–Y05 | `Older` | Owner, `More`, PL/SQL, gekürzte Texte | – C6 |
| Y06, Y07 | `Span`, `Search` | Datum über mehrere Tage, PL/SQL ungefiltert | – C6 |
| L01, L02 | `SchemaHistoryDialog` | späte Antwort zählt; `MarkSeenAsync` ohne Bericht | – unschädlich |
| L03–L08 | `SchemaHistoryDialog` | Links fremder Einträge, Ausgeblendetes, 30er-Grenze, An- und Abmelden, „nicht lesbar“ | – C7 |
| N01–N03 | `SchemaChangeList` | Entferntes anklickbar; „aus FerretSharp“ fehlt | – C7 |
| V01, V02 | `SinceLastVisitStatus` | ✕ ohne gezeigten Bericht; trotz Einstellung sichtbar | – C7 |
| X01–X04 | `WorkspaceLifecycle.Connections` | Verlauf und Stände zulassen und löschen | – C8 |
| X05–X07 | `ShellController`, `StatementRunner`, `ShellState` | `NoteOwnDdl` nicht angeschlossen, DDL nicht gemeldet, Dialog bleibt vorgemerkt | – C8 |
| R01–R03, R06, R07, R09 | `GrantDraft`, `SchemaCache` | Hinweise zu REVOKE, weitere Synonyme | je ein vorhandener Test |
| R04, R05 | `SynonymDraft` | späte Antwort zählt; `PUBLIC` ohne Warnung | – C9 |
| R08, R10–R13 | Suche, Markierung, `PlSqlErrorsView` | Reihenfolge, Rang, weitere Synonyme, verdeckter Status | – C9 |

## Teil D – Doku und Regeln

`docs/features.md` verspricht, dass offene Tabs dem neuen Schema folgen (A5): Der Code zieht nach. ADR 0078 bekommt einen Nachtrag zu A1, A2 und dem Rand, dass ein Login mit reinen SELECT-Grants fremde Indizes in `ALL_OBJECTS` nicht sieht. Der Kommentar in `AppPaths` nennt zwei statt drei Dateien je Verbindung.

## Offen – braucht eine Entscheidung

Entschieden am 2026-12-29: beide wie vorgeschlagen (Protokoll [R38](../work-packages/r38-review-schema-objects.md)).

1. **Grenzen, Invarianten und Blickwinkel** des Ablaufs in `flows.md` sind weiter ein Vorschlag. Sie haben sich in zwei Reviews bewährt; Vorschlag: bestätigen.
2. **A14, gelöschter Package-Body:** Entschieden ist „neue, entfernte und ungültig gewordene Einheiten“. Ein gelöschter Body ist keins davon, und eine neue Art im Verlauf könnte eine ältere FerretSharp-Version nicht lesen. Vorschlag: als „ungültig geworden“ melden, denn aufrufbar ist das Package nicht mehr. Alternative: so lassen.

## Anhang – Landkarte (Snapshot 568e1536)

Nach den Hinweisen der Agenten ergänzt: „Synonym löschen“ auch aus Objektmenü und Tabellenkopf (`RequestSynonymDrop`); Agenten lesen über denselben Cache und Reader; `SchemaCompareLoader` ist der Leseweg der Struktur; DDL mit offenem Ausgang (A7) und mit gescheitertem Kompilieren gehört zu E14, DDL über den PL/SQL-Weg (`EXECUTE IMMEDIATE`) läuft daran vorbei; ein Import vergibt eine neue Id, `AllowAsync` läuft beim Verbinden.

Pfade: `Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`.

### Träger und ihre Zustände
- `SchemaCache` (`Core/Schema`): leer → `Fill` aus der Datei (`IsFromCache`) → Abgleich (`LoadAsync` → `Apply`, `EndCheck`) → aktuell; ein Objekt je Verbinden, Schlüssel für „einmal je Verbinden“
- `SchemaState`/`SchemaStateStore`: drei Dateien je Verbindung im Cache-Ordner: Stand für das Verbinden (`{id}.json`), gesehen (`.seen.json`, `SeenState`), zuletzt gelesen (`.read.json`, `LastReadState`, neu WP-120)
- `ObjectStamps` (neu): Stempelliste aus `ALL_OBJECTS` vor dem Lesen → `StampMove` (Known, Structure, Units); `Agree`
- `SinceLastVisitService` (Singleton, 963 Zeilen, größter neuer Teil): je Verbindung `Entry` (Baseline = gesehen, `Now` = zuletzt gelesen, `Report`, `ModelNow`), `_lastRead` (mit `ConnectLife`), `_checking` (eine Prüfung zugleich), `_checks` je `SchemaCache` (`Asked`, `Moved`), `_structureRead` (30 min), `_own` (DDL von hier), `_unwritten` (Verlauf, den die Datei nicht nahm)
- `OwnDdl.Of(statement)` → `OwnChanges.Mark` (eigene Änderungen und was Oracle mitnimmt) → `OwnChanges.TakeOver` (in den gesehenen Stand)
- `SchemaHistoryEntry`/`SchemaHistoryStore` (`schema-history\{id}.json`, über `HistoryFileStore`): höchstens 500 Einträge, 20.000 Änderungen, 1.000 je Eintrag, Texte auf 500 Zeichen
- `SchemaWatch` (Singleton): Timer 1 min, je Verbindung 15 min
- `SchemaHistoryView` (rein: `Older`, `Search`, `ByDay`, `Span`), `SchemaHistoryDialog`, `SchemaChangeList`, `SinceLastVisitStatus`
- `GrantDraft`/`SynonymDraft` → `DdlDraftPanel`; `LoadingViewBase`/`DetailViewBase`; `FavoriteService`, `RecentObjects`; `ExplorerList`; `QuickPalette`/`QuickPaletteSearch`

### Eintrittspunkte
**Lesen**
- E1 Verbinden ohne Cache → `SchemaCache.LoadAsync`; mit Cache → `Fill`, danach `SchemaAfterConnect` → `WorkspaceLifecycle.CheckCachedSchemaAsync`
- E2 „Schema neu laden“ (Explorer, F5, Menü, Verlaufsdialog) und Neuladen nach DDL → `WorkspaceLifecycle.Schema`
- **E3 Prüfung nach dem Verbinden:** `SchemaAfterConnect` → `SinceLastVisitService.CheckAsync` → `CheckConnectAsync`: Stempel → PL/SQL-Liste, wenn sie nicht passt (`Agree`) → `FreshOf`/`ReadLastAsync`, `ReadSeenAsync` → unverändert / vorhin gelesen / Struktur lesen → `RememberAsync` → `ReportAsync`
- **E4 Prüfung im Hintergrund:** `Shell` → `SchemaWatch.Start` → `TickAsync` → `NextDue` → `CheckAgainAsync` → `CheckOpenAsync` (oder `CheckConnectAsync`, wenn die erste scheiterte)
- E5 Detailansichten einer Tabelle (Abhängigkeiten, DDL, Rechte, Synonyme) und PL/SQL-Tab (Quelltext, Parameter, Fehler, Abhängigkeiten)
**Finden und Zeigen**
- E6 Explorer: Filter, Abschnitte, Buchstaben, Quelltextsuche, Favoriten, „Im Explorer zeigen“, Menüs
- E7 Schnellsuche samt Spalten und „zuletzt geöffnet“, Befehlspalette
- **E8 Statusleiste** „N Änderungen seit …“ → Verlauf öffnen bzw. ✕ (`DismissAsync`)
- **E9 Schema-Verlauf:** Statusleiste, Palette, Menü der Verbindung → `Shell.OpenSchemaHistory` → Dialog: `MarkSeenAsync`, `HistoryAsync`, Suche, „Ältere“, Objekt öffnen, „Schema neu laden“, Einstellung
- **E10 Modellberichtspunkte** im selben Bericht: `WatchModel` → `TakeAsync`
**Ändern**
- E11 Rechte vergeben und entziehen (Objekt, Schema), E12 Synonym anlegen und löschen (Ansicht, Liste, Objektmenü), E13 View aus dem Abfrage-Designer – je bis zur Bestätigung
- **E14 Eigenes DDL** (jeder Schemaweg: Designer, Rollout, Vergleich, SQL-Editor, Grants, Synonyme, Datenqualität) → `WorkspaceLifecycle.DdlRan` → `NoteOwnDdl`
**Ende**
- E15 Trennen, Neuverbinden, Verlust → `Entry.WatchConnection` → `Forget`; Verbindung bearbeiten (andere Adresse, User, Schema), löschen (`SchemaHistoryStore.DeleteAsync`, `SchemaStateStore.ForgetAsync`), wieder importieren (`AllowAsync`); Einstellungen „Änderungen seit …“ und „Im Hintergrund prüfen“ aus und an; zwei Fenster; Ende der App

### Dateien
**Ganz lesen (rund 10.000 Zeilen):**
- **Schwerpunkt:** `UI/State/Schema/`: `SinceLastVisitService` 963, `SchemaWatch` 89, `SchemaHistoryView` 60, `SchemaAfterConnect` 46; `Core/Compare/`: `OwnDdl` (mit `OwnChanges`) 225, `SchemaChanges` 139, `SchemaHistory` 100, `SinceLastVisitRows` 66; `Core/Schema/ObjectStamps` 92, `SchemaStateStore` 243, `SchemaState` 37; `Core/Workspaces/HistoryFileStore` 164; `UI/Components/Shell/`: `SchemaHistoryDialog` 237, `SchemaChangeList` 175, `SinceLastVisitStatus` 36
- `Core/Schema/`: `SchemaCache` 805, `SchemaModel` 455, `PlSqlObjects` 243, `ObjectDetails` 222, `PlSqlArguments` 95, `BaseTables` 94, `Grants` 80, `InferredRelations` 73, `Synonyms` 54, `Favorites` 52, `SchemaObjects` 38
- `Core/Oracle/OracleSchemaReader`: `.cs` 555, `.PlSql` 277, `.ObjectDetails` 226, `.Synonyms` 131, `.Grants` 100
- `Core/Ddl/`: `GrantDdl` 36, `SynonymDdl` 36, `ViewDdl` 15; `Core/Query/Search/`: `TextSearch` 117, `ColumnQuickSearch` 90, `NameRank` 75, `ObjectSearch` 74, `ColumnSearch` 36
- `UI/State/Schema/`: `GrantDraft` 315, `ExplorerList` 125, `FavoriteService` 112, `SynonymDraft` 102, `RecentObjects` 96, `ListOrder` 68, `PlSqlMarkers` 29, `NameList` 20; `UI/State/Shell/QuickPaletteSearch` 124
- `UI/Components/Schema/`: `Explorer` 748, `SynonymsView` 248, `SynonymListView` 227, `GrantsView` 208, `DetailViewBase` 101, `DependencyList` 97, `ObjectHeader` 88, `DdlView` 76; `UI/Components/PlSql/`: `PlSqlTabView` 187, `PlSqlHeader` 111, `PlSqlSourceView` 80, `PlSqlParametersView` 77, `PlSqlErrorsView` 43

**Nur der Code-Teil:** `GrantListView` 481, `GrantDraftForm` 139, `QuickPalette` 639.

**Nur die genannten Member:** `WorkspaceLifecycle.Schema` (`CheckCachedSchemaAsync`, Neuladen, `RebuildChangedTabsAsync`), `WorkspaceLifecycle.Connections` (Löschen und Zulassen der Dateien), `WorkspaceLifecycle.DdlRan` und seine Aufrufer, `ShellState` (`OpenSchemaHistory`, Öffnen von Tabelle und PL/SQL), `Shell.razor` (`SchemaWatch.Start`, `ConnectionLost`), `Core/Compare/SchemaDiff` (was verglichen wird), `Core/Oracle/OracleSchemaReader.Snapshot` (was gelesen wird), `Core/Query/SqlEditor/SqlAnalysis` (`DdlTableOf`, `DdlTargetAt`, `DdlName`), `UI/State/Settings/SettingsCatalog` (die zwei Einstellungen)
