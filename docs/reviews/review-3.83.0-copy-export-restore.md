# Tiefen-Review Kopieren, Export, Datenvergleich und Wiederherstellen 3.83.0 (2026-12-24)

Auftrag des Nutzers (2026-12-24): `/deep-review Auto Thema "Kopieren, Export, Datenvergleich und Wiederherstellen"`. Der Ablauf wurde noch nie vollständig gelesen; Leseweg- und SQL-Review hatten ihn ausdrücklich ausgelassen. Er hat drei Teile: Zeilen, die FerretSharp verlassen (Zwischenablage, Dateien), Zeilen in eine andere Verbindung und Zeilen zurück aus der Vergangenheit. Grenzen, Invarianten und Blickwinkel (`flows.md`) hat der Nutzer nach der Umsetzung bestätigt (2026-12-24).

Zuerst entstand eine **Landkarte** (Anhang): 30 Eintrittspunkte, rund 7.800 Zeilen vollständig, dazu etwa 1.800 aus geteilten Dateien. Dann lasen fünf parallele Agenten nach Blickwinkel, nur lesend, auf `33073a16` (3.83.0 plus Unreleased mit R13 bis R19):
- **ED** – Daten hinaus (Zwischenablage, CSV, Excel, INSERT)
- **ER** – Daten in eine andere Verbindung, Vergleich, Zurücksetzen
- **ES** – Zustand und Wettläufe
- **EG** – Sperren, Prod, Sicherheit
- **ET** – Tests, mit einer Mutations-Stichprobe in vier eigenen Kopien

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Gemessen** = gegen Oracle 23 Free und SQL*Plus 23.26 in einem eigenen Container (19c und ältere Clients nicht geprüft). **Nachgestellt** = ein Test zeigt das falsche Verhalten; diese Tests werden Teil von R20 und sind vor dem Fix rot. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten. Excel ließ sich auf diesem Rechner nicht fernsteuern; was Excel, Word und Teams aus einer Datei oder der Zwischenablage machen, ist nirgends gemessen.

**Stand:** umgesetzt als R20 (Branch `wp/r20-review-copy-export-restore`, Protokoll `docs/work-packages/r20-review-copy-export-restore.md`, Release 3.84.0) im Auto-Modus; was dabei Geschmackssache war, hat der Nutzer danach bestätigt („Entscheidungen des Nutzers“ unten).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-24) | Ergebnis |
|---|---|---|
| 1 | Hinaus gehen genau die Zeilen und Spalten des Befehls | Auswahl, Reihenfolge und Nachlesen halten. Nicht: A12, A30; Rand A33 |
| 2 | Jeder Wert kommt an, wie er ist, oder eine Warnung nennt den Verlust; nichts wird Formel, Markup oder Code | hält nicht: **A1**, A5, A7, A8, A9, A10, A11, A17; Rand A34–A36, A38 |
| 3 | Ein INSERT-Skript läuft, wie es dasteht, und ergibt seine Zeilen | hält nicht: **A1**, A5–A8; Rand A37 |
| 4 | Eine Datei ist ganz oder nicht da; jedes Lesen ist abbrechbar und sperrt nichts Fremdes | Temp-Datei und Token halten. Nicht: A13, A24–A26, A28, A29 |
| 5 | Eine Kopie schreibt genau die Vorschau, als ein Schreibvorgang, nur wo geschrieben werden darf | Savepoint, Reihenfolge und Sperren halten. Nicht: A14, A15, A20–A22, A27; Rand A39–A45 |
| 6 | Der Vergleich zeigt jeden Unterschied der verglichenen Spalten und keinen falschen | `MINUS`, Paaren und Abschneiden halten. Nicht: A16, A23 |
| 7 | Ein Zeitpunkt gehört zu seiner Datenbank; Zurücksetzen ergibt den Stand von damals und überschreibt nichts still | Datenbank hält. Nicht: **A2**, **A3**, **A4**, A18, A19; Rand A46, A47 |
| 8 | Nur über die Lesesperre, in der richtigen Session, auf Prod kein Wert im Log | Leseweg und Session halten. Nicht: A14 |

Vier Ursachen tragen die meisten Befunde:
- **Zurücksetzen glaubt dem Diff statt der Tabelle:** Es entscheidet nach „neu, geändert, gelöscht“ von vorhin und fragt nicht, was damals und jetzt wirklich da ist (A2–A4, A18).
- **Ein Literal ist mehr als verdoppelte Hochkommas:** Zeilenumbruch, Länge und Zeichensatz entscheiden, ob ein INSERT-Skript die Zeile ergibt (A1, A5, A6, A8).
- **Die Kopie prüft, ob Werte passen, aber nicht, ob sie so bleiben,** und merkt sich nicht, wogegen geprüft wurde (A15, A20, A21).
- **Ein Ergebnis kennt seine Herkunft nicht:** Filter, Zeit und Session stehen daneben statt daran (A23–A25).

## Ohne Befund geprüft (Auszug)

- **Zahlen und Zeiten:** `decimal` und `BigNumber` ohne Umweg über `double`, über 15 Stellen in Excel als Text, NaN und Infinity in allen Formaten, TIMESTAMP(8/9) mit Warnung, DATE vor 1900.
- **CSV, HTML, Markdown:** Trenner, Anführungszeichen, Kodierung, CF_HTML-Offsets in UTF-8-Bytes, `<!--EndFragment-->` in einem Wert. In Excel nie eine Formel (`=HYPERLINK(…)` bleibt Text).
- **Welche Zeilen:** „Alle Zeilen“ liest dieselbe Abfrage wie das Grid ohne Seite, Filter und Sortierung vom Öffnen des Menüs. Nachgelesene Lücken prüft der Anker davor und danach. Ausstehende Werte gehen in allen Kopierwegen mit, unsichtbare Spalten nur, wenn gezeigt.
- **Kopie:** ein Savepoint für alle Schritte, jeder Fehler geht dorthin zurück, nie ein Commit; Sperre im Dialog, im Manager und in der Session; Redo nur in offener Schreibtransaktion.
- **Traversierung:** Selbstbezug, mehrere Wege zur selben Zeile, Eltern bis zum Ende der Kette, abgewählte Eltern samt Reihenfolge.
- **Vergleich:** Filter und Binds auf beiden Seiten, abgeschnittener letzter Schlüssel, seit dem Start hinzugefügte Spalten, wiederverwendete ROWID.
- **Startpunkt:** gehört zur Datenbank, wird vor jedem Vergleich geprüft; Verwerfen und Neusetzen in jeder Reihenfolge.
- **Log auf Prod** bei Export, Vergleich und Zurücksetzen: maskiert. Agenten erreichen den Ablauf nicht.
- **Widerlegt:** ein CLOB als stiller Ersatz in einer `VARCHAR2`-Spalte. Oracle nimmt zusammengesetzte Literale bis 4.000 Byte (gemessen).

## Teil A – Fehler und Sicherheit

Pfade ab `src/`; `Core/` = `FerretSharp.Core/`, `UI/` = `FerretSharp.UI/`, `App/` = `FerretSharp.App/`; `IE` = `Core/Query/InsertExport.cs`, `DR` = `Core/Data/DataRestore.cs`, `CTR` = `Core/Data/ChangeTracker.Restore.cs`, `SCP` = `Core/Relations/SubgraphCopyPlanner.cs`, `SC` = `Core/Relations/SubgraphCopy.cs`, `Dialog` = `UI/Components/Grid/SubgraphCopyDialog.razor`, `WLD`/`WLT` = `UI/State/Workspaces/WorkspaceLifecycle.DataDiff.cs`/`.TimeTravel.cs`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | ED1, ED2, EG3 | `IE:130` | **Ein Zeilenumbruch in einem Wert macht aus dem Rest des Werts Befehle.** SQL*Plus beendet ein Statement am `;` am Zeilenende und an einer Leerzeile, auch mitten im Literal. Der Wert `erledigt;⏎DELETE FROM VICTIM;` hat im Test die fremde Tabelle geleert. Ohne `;` ändert sich der Wert: Unter Windows wird LF in der Zwischenablage zu CRLF, das Skript schreibt ein Zeichen mehr, eine IN-Liste findet ihre Zeile nicht.<br>→ CR und LF nie roh schreiben, sondern `'…'\|\|CHR(10)\|\|'…'`. | gemessen (SQL*Plus); CRLF aus Quellen |
| A2 | ER1 | `DR:32`, `:43-48` | **„Zurücksetzen“ löscht eine Zeile, die damals schon da war.** Vergleich mit Filter `STATUS = 'done'`; eine Zeile wechselt von `open` auf `done` und steht als „neu“ da. Zurücksetzen macht daraus ein DELETE statt `open`. Die Gegenrichtung zählt als „inzwischen wieder da“ und lässt sich nie zurücksetzen.<br>→ Den damaligen Stand für alle Schlüssel lesen und nach Vorhandensein entscheiden: beide da → UPDATE, nur jetzt → DELETE, nur damals → INSERT. | nachgeprüft, nachgestellt |
| A3 | ER2 | `WLT:255` | **Row Movement: Der Hinweis führt zum Löschen der einzigen Fassung.** Eine verschobene Zeile steht als „gelöscht“ (alte ROWID) und „neu“ (neue ROWID) da. Die Meldung rät, die gelöschten abzuwählen; übrig bleibt ein DELETE der noch vorhandenen Zeile.<br>→ Bei Row Movement nur geänderte Zeilen zurücksetzen. | nachgeprüft, nachgestellt |
| A4 | ER3 | `DR:43-52` | **Was nach dem Vergleich geändert wurde, wird still überschrieben oder gelöscht.** 10:00 verglichen, 10:15 ändert ein Kollege eine andere Spalte derselben Zeile, 10:20 zurückgesetzt: Seine Änderung ist weg. Der jetzige Stand wird gelesen, aber nie mit dem des Vergleichs verglichen; der Flush sieht keinen Konflikt.<br>→ Weicht die Zeile vom Vergleich ab: auslassen, zählen, „vergleiche neu“. | nachgeprüft, nachgestellt |

### Mittel – hinaus

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A5 | ED3 | `IE`, `Build` | **SQL*Plus lässt lange Zeilen weg:** Ein INSERT je Zeile; ab 5.000 Zeichen „SP2-0027 … line ignored“, ältere Clients ab 2.500. Diese Datensätze fehlen, der Rest läuft.<br>→ Spalten und Werte umbrechen, lange Literale teilen. | gemessen (Grenze 4.999) |
| A6 | ED4 | `IE`, `Literal` | **Texte über 4.000 Byte ergeben ORA-01704,** ohne Hinweis: JSON, XMLTYPE, LONG aus einem SQL-Ergebnis.<br>→ `TO_CLOB('…')\|\|TO_CLOB('…')`, XMLTYPE darum herum; LONG und LONG RAW als NULL mit Warnung. | gemessen |
| A7 | ED5, EG6 | `IE`, `ForTable`; `ExportMatrix.CopyInsertAsync` | **INSERT aus einem SQL-Ergebnis schreibt in die falsche Spalte oder läuft nicht:** `PREIS_NETTO AS PREIS` landet in `PREIS`; `ROWID`, `COUNT(*)` und doppelte Namen ergeben ORA-01733, ORA-00904, ORA-00957; ein Name mit `"` wirft und reißt den Tab in die Fehlerseite.<br>→ Herkunft der Spalte nutzen, Fremdes weglassen, beides im Kopf nennen. | gemessen (Fehler), nachgeprüft |
| A8 | ED6 | `ExportMatrix.razor:187` | **Umlaute kommen falsch an:** Die Datei ist UTF-8, SQL*Plus liest sie unter Windows üblicherweise als CP1252; `Müller` wird 7 Zeichen lang, ohne Fehler.<br>→ Kopfzeile bei Nicht-ASCII. | gemessen |
| A9 | ED7 | `Core/Data/CopiedTable.cs`, `AppendHtml` | **„Als Tabelle kopieren“ verliert mehrfache, führende und schließende Leerzeichen und Tabs** (`AB  12` → `AB 12`): HTML fasst sie zusammen, und Excel und Word nehmen das HTML vor dem Text.<br>→ Leerzeichen festhalten, wie Office es selbst schreibt. | HTML nachgeprüft, Office nicht gemessen |
| A10 | ED8, EG8 | `Core/Data/XlsxExport.cs`, `Text` | **Excel bekommt andere Texte:** `_x0041_` liest Excel als `A`; Steuerzeichen verschwinden, ohne dass es jemand sagt; U+FFFE und U+FFFF machen die Datei ungültig, der Export meldet Erfolg.<br>→ `_` maskieren, Steuerzeichen als `_xHHHH_` schreiben, die zwei Nicht-Zeichen weglassen und warnen. | Bibliothek gemessen, Excel nicht |
| A11 | EG4 | `IE:144` | **Ein Typname mit `*/` bricht aus dem Kommentar aus** und wird im Skript zu Befehlen.<br>→ Blockkommentar über einen Helfer neben `SqlComment.Of`. | nachgeprüft, nachgestellt |
| A12 | ED9 | `UI/State/Export/ExportActions.cs`, `SaveAllRowsAsync` | **„Alle Zeilen“ sagt nichts über ausstehende Änderungen,** „Alle Werte“ derselben Tabelle schon. Die Datei hat die alten Werte.<br>→ dieselbe Notiz. | nachgeprüft |
| A13 | ED10, EG11, ES-6 | `App/Services/FileSaveService.cs:18`, `:29` | **INSERT-Skript, LOB- und Verbindungsdatei ersetzen eine vorhandene Datei nicht als Ganzes:** Bricht die Freigabe ab, ist die alte weg und die neue halb. Das INSERT entsteht außerdem im UI-Thread vor dem Dialog.<br>→ `AtomicFile`, INSERT im Hintergrund. | nachgeprüft |

### Mittel – in eine andere Verbindung

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A14 | EG1 | `Dialog:433`, `UI/State/Shell/DbCalls.cs:62` | **Werte aus Prod stehen im Klartext im Log, wenn das Ziel nicht Prod ist:** Schlüssel bei einer gescheiterten Prüfung, alle Werte einer Zeile bei einem gescheiterten „Aktualisieren“. Maskiert wird nach dem Ziel.<br>→ maskieren, sobald Quelle oder Ziel maskiert, auch beim Redo. | nachgeprüft, nachgestellt |
| A15 | EG2 | `UI/State/Copy/SubgraphCopyDraft.cs:189` | **Die geprüfte Vorschau überlebt das Neuverbinden des Ziels,** auch auf eine andere Datenbank (Adresse geändert, „Später“). „Aktualisieren“ überschreibt dann Zeilen, die niemand gesehen hat. Nach einem Rollback im Ziel fehlen Eltern, die als vorhanden galten.<br>→ Der Plan merkt sich Session und Schreibstand des Ziels; weicht etwas ab, neu lesen. | nachgeprüft, nachgestellt |
| A16 | ER10 | `Core/Query/QueryBuilder.Diff.cs` | **Vergleich: Eine Änderung nur am Offset fehlt.** `MINUS` vergleicht TIMESTAMP WITH TIME ZONE als Zeitpunkt; `12:00 +02:00` und `10:00 +00:00` gelten als gleich.<br>→ Zeitzone zusätzlich vergleichen. | gemessen |
| A17 | EG5 | `SubgraphCopyDraft.cs:223` | **Die Kopie liest LOBs ohne Größengrenze:** 3.000 Dokumente zu 2 MB sind 6 GB über das VPN in den Speicher.<br>→ Erst Längen lesen, über einer Grenze ablehnen. | nachgeprüft |

### Mittel – zurücksetzen

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A18 | ER4 | `CTR:62`, `:191` | **Tabelle ohne Primärschlüssel: Zweimal zurücksetzen verdoppelt gelöschte Zeilen.** Die ROWID der zurückgeholten Zeile ist neu, nichts erkennt sie wieder.<br>→ Neue Zeilen merken sich, woher sie kommen; das Ergebnis der Tabelle gilt danach als veraltet. | nachgeprüft, nachgestellt |
| A19 | ER5 | `Core/Data/ChangeTracker.cs:730` | **Selbstbezug lässt sich nicht in einem Zug zurücksetzen:** UPDATE auf den Vorgesetzten läuft vor dessen INSERT (ORA-02291), DELETE des Elternteils vor dem des Kindes (ORA-02292).<br>→ Zeilen einer Tabelle mit Selbstbezug ordnen. | nachgeprüft |

### Mittel – Planung der Kopie

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A20 | ER7 | `SCP:378` | **Ein teilweise leerer Unique-Schlüssel gilt als konfliktfrei.** Oracle lehnt `('A', NULL)` beim zweiten Mal ab; die Vorschau sagt „neu“, das Schreiben scheitert.<br>→ Nur ganz leere überspringen, teilweise leere mit `IS NULL` nachlesen. | gemessen |
| A21 | ER8 | `SC:55` | **Werte gleicher Art werden still gerundet:** `1,2345` in `NUMBER(12,2)` wird `1,23`, ein TIMESTAMP in DATE verliert die Bruchteile. Gesagt wird nur „Werte passen vielleicht nicht“.<br>→ Betroffene Werte zählen: Warnung, im Schlüssel Fehler. | gemessen |
| A22 | ER9 | `UI/Components/Grid/TabView.razor:384` | **Ausstehende Änderungen der markierten Zeilen fehlen in der Kopie,** ohne Hinweis; eine zum Löschen vorgemerkte Zeile geht mit.<br>→ Hinweis mit Anzahl. | nachgeprüft |

### Mittel – Zustand

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A23 | ES-2, ES-3 | `UI/State/Tabs/DataDiffTab.cs:78`, `:109` | **Ein Ergebnis steht unter fremdem Filter und fremder Zeit:** Neuer Filter bei laufendem Vergleich → die Zeilen der ganzen Tabelle stehen unter „1 Filter“. „Verglichen um 11:00“ gilt auch für Tabellen von 10:00 und nach einem Abbruch.<br>→ Ergebnis gehört zu seinem Eintrag und trägt seine Zeit. | nachgeprüft, nachgestellt |
| A24 | ER6, ES-1 | `WLT:30`, `:40` | **Der Zeitpunkt rutscht um die Wartezeit nach hinten:** Der Abstand entsteht beim Klick, gerechnet wird nach dem Öffnen der Session (bis 30 s). Der Fehler, den man sucht, liegt dann schon davor.<br>→ Abstand erst vor dem Statement berechnen. | nachgeprüft, nachgestellt |
| A25 | ES-5 | `UI/State/Workspaces/WorkspaceEditing.cs:387` | **Export aus einem Zeitreise- oder beobachteten Tab sperrt den Workspace grundlos:** kein Commit, kein Rollback, minutenlang, mit falscher Begründung.<br>→ Nur Lesen auf der Workspace-Session sperrt. | nachgeprüft, nachgestellt |
| A26 | ES-7 | `Core/IO/AtomicFile.cs:43` | **Zwei Exporte in dieselbe Datei: Der spätere ersetzt den ersten still,** beide melden „gespeichert“.<br>→ Zweiten Export auf dasselbe laufende Ziel ablehnen. | nachgeprüft |
| A27 | ES-8, ES-20 | `Dialog:172`, `:477` | **„Abbrechen“, × und Esc brechen eine laufende Kopie nicht ab,** sie schließen nur den Dialog und nehmen ihr den Abbruch. Ein Doppelklick nimmt der ersten Kopie die Anzeige.<br>→ Während des Schreibens heißt Abbrechen abbrechen. | nachgeprüft |
| A28 | ES-9 | `UI/State/Workspaces/WorkspaceEditing.Undo.cs:173` | **Redo einer Kopie oder eines Statements ist nicht abbrechbar** und wartet unbegrenzt auf eine fremde Sperre; der einzige Ausweg kostet die Transaktion.<br>→ Token durchreichen, Abbrechen anbieten. | nachgeprüft |
| A29 | ES-10, ES-13 | `Dialog:145`, `:426-432` | **Stilles VPN beim Lesen im Kopier-Dialog: kein Ausweg.** „Abbrechen“ bleibt wirkungslos stehen. Ein Abbruch zwischen Quelle und Ziel lässt den Dialog in „Wird gelesen“ hängen, ein schneller zweiter Klick startet ein zweites Lesen.<br>→ `RunProgress` auch beim Lesen, je Schritt mit der passenden Verbindung; Zustand im UI-Thread setzen. | nachgeprüft |
| A30 | ES-4 | `Core/Connections/ReadSession.cs:386`, `Core/Data/RowExport.cs` | **Abbruch eines Exports kann den Tab in die Fehlerseite werfen:** Das Lesen wird losgelassen, während noch geschrieben wird; das Entsorgen wirft dann und verdrängt den Abbruch.<br>→ Vor dem Entsorgen auf das laufende Schreiben warten. | .NET-Verhalten nachgestellt |
| A31 | ES-11 | `WorkspaceLifecycle.Windows.cs:172`, `WLD:136-187` | **Verbindung verschieben während Vergleich oder Zurücksetzen:** Fortschritt, Ende und Meldungen gehen an das alte Fenster.<br>→ Läuft etwas davon, erst fertig werden lassen; Meldungen an das Fenster der Verbindung. | nachgeprüft |

### Klein

| # | IDs | Befund und Vorschlag |
|---|---|---|
| A32 | ED11 | Markierter Bereich: Die Meldung nennt die markierte Größe, auch wenn weniger Zeilen kamen. → Abweichung nennen. |
| A33 | ES-16, ES-17 | Nachlesen, das mit dem Tab endet, sagt nichts → melden. Ein spätes Ergebnis überschreibt, was inzwischen kopiert wurde – bleibt so: Es meldet sich, und Minuten des Lesens zu verwerfen wäre schlechter. |
| A34 | ED12 | Ein nicht lesbarer Wert steht als `NULL /* … */` in der IN-Liste; `NOT IN` findet dann nichts. → weglassen. |
| A35 | ED13 | Eine Zeit außerhalb von .NET geht als Platzhalter `‹TIMESTAMP›` ohne Warnung in CSV und Excel. → Warnung. |
| A36 | EG7 | Köpfe von „Als Tabelle kopieren“ haben kein Text-Format: `1/2` wird in Excel ein Datum, `-BETRAG` eine Formel. → wie Textzellen. |
| A37 | ED14, ED15 | `TIMESTAMP WITH LOCAL TIME ZONE` im INSERT hängt an der Zeitzone der Session; `&` in Namen löst den Hinweis nicht aus. → Kopfzeilen. |
| A38 | ED15, EG9 | Schnitte trennen Surrogatpaare; das Blatt `History` ist in Excel reserviert. → Schnitt anpassen, `HISTORY_`. |
| A39 | ER11 | **Widerlegt (gemessen):** Ein leerer LOB bleibt leer, auch in einer NOT-NULL-Spalte. |
| A40 | ER12 | Virtuelle Quellspalte, die im Ziel eine echte ist, fehlt ohne Meldung. → Warnung, bei NOT NULL Fehler. |
| A41 | ER13 | CHAR-Schlüssel gegen VARCHAR2: „Aktualisieren“ nimmt den aufgefüllten Wert und scheitert. → Schlüssel aus der gefundenen Zielzeile; behebt auch den Backlog-Punkt zu TIMESTAMP(9). |
| A42 | ER14 | Ein CHAR-Schlüssel nur aus Leerzeichen wird als NULL gesucht. → Wert behalten. |
| A43 | ER15 | Zwei Quellzeilen mit demselben Zielschlüssel: Die letzte gewinnt still. → Fehler. |
| A44 | ER16 | Deaktivierte Unique-Constraints zählen als Schlüssel. → nur durchgesetzte. |
| A45 | ES-12, EG10, ER19 | „Aktualisieren“ prüft nicht, ob die Zielzeile seit der Vorschau geändert wurde; das Ziel zeigt nicht, dass es Prod ist; Startzeilen zählen nicht gegen die Grenze. → prüfen, kennzeichnen, zählen. |
| A46 | ER17 | Doppelte Stunde der Zeitumstellung: „vor 60 min“ wird zu „jetzt“ oder „Zukunft“. → Schnellwahl behält ihren Zeitpunkt. |
| A47 | ER18, ES-14, ES-23 | Eine geänderte LONG-Spalte bleibt liegen, die Zeile zählt als zurückgesetzt; Haken verschwinden auch nach einem Abbruch; `BeginRestore` lehnt still ab. → sagen, Haken behalten. |
| A48 | ES-15, ES-21 | Der erste Eintrag kommt aus dem Tab nach dem Warten, nicht beim Klick; eine entfernte Tabelle wird trotzdem noch gelesen. |
| A49 | ES-18, ES-19 | Verdacht: Eine hängende Freigabe hält den Workspace gesperrt; beim Beenden kann eine Temp-Datei liegen bleiben. |
| A50 | ER20 | Verdacht: Zeichen, die der Zeichensatz des Ziels nicht kennt, kommen als `?` an. |
| A51 | E2E (M) | Beim E2E gefunden, vorher schon so: **Nach einem neuen Filter sind andere Zeilen markiert.** AG Grid merkt sich die Auswahl nach dem Zeilenindex; aus Kunde 2 und 7 wurden 4 und 14, und Kopieren, Export und Löschen nahmen diese. → Auswahl beim Neuladen von vorn verwerfen, wie schon bei markierten Zellen. |

## Teil B – Struktur

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | ER1–ER4 | **Zurücksetzen nach Vorhandensein:** `DataRestore` liest damals und jetzt für alle Schlüssel, vergleicht mit dem Diff und gibt fertige Fälle weiter; `ChangeTracker.Restore` kennt keinen Diff-Status mehr (A2–A4). | M |
| B2 | ED1–ED6 | **Ein Ort für Oracle-Literale in Skripten:** Zeilenumbrüche, Länge und Teilung in `OracleLiteral`, INSERT und IN-Liste nehmen denselben Weg (A1, A5, A6). | S |
| B3 | ES-2, ES-3 | **Ein Diff-Ergebnis trägt Eintrag und Zeit** (A23). | S |

## Teil C – Tests

Mutations-Stichprobe (ET): 157 Brüche, je gegen Core.Tests (4986) und UI.Tests (2192). **94 überleben,** davon fängt 5 nur ein Integrationstest, 8 sind gleichwertig oder eine zweite Sicherung. Die Formate und der Core-Teil des Zurücksetzens sind gut gesichert. Von der Kopie in eine andere Verbindung fangen die Tests 5 von 31 Brüchen, und von den Razor-Komponenten des Ablaufs hatte nur `ExportStatus` einen Test.

| Invariante | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 |
|---|---|---|---|---|---|---|---|---|
| Brüche | 31 | 26 | 8 | 17 | 31 | 15 | 26 | 3 |
| gefangen | 13 | 16 | 5 | 7 | 5 | 3 | 14 | 0 |

| # | IDs | Lücke | Schwere |
|---|---|---|---|
| C1 | ET-1 | **Abgebrochene Kopie** (K22–K25): Nichts prüft, dass ein Abbruch zum Savepoint zurückrollt. | M |
| C2 | ET-2, ET-3, ET-4 | **`SubgraphCopyDraft`** (K15, K18–K20): ganze LOBs, Konfliktmodus nach einem Zielwechsel, abgewählte Eltern. | M |
| C3 | ET-5, ET-6 | **Planer und Traversierung** (K01, K05–K14, K16, K31): Kreise, Views, CHAR-Schlüssel, zweiter Unique-Schlüssel, wartende Eltern. | M |
| C4 | ET-7 | **`ExportMatrix` und `ResultMenu`** (E01–E04): „Alle“ könnte still nur die markierten Zeilen schreiben. | M |
| C5 | ET-8 | **Grid-Seite des Kopierens** (G01–G08, E06, E07): ausstehende Werte, Reihenfolge, fehlende Zeilen. | M |
| C6 | ET-9 | **LOB-Vorschau kopiert, dann eingefügt** (A05, A10): setzt die nächste Zelle auf NULL. | M |
| C7 | ET-10 | **Gescheiterte Lücke** (M08): `CellCopiesTests.A_read_that_failed_copies_nothing` erreicht das Lesen nicht mehr. | M |
| C8 | ET-11 | **Export hält den Workspace** (A03, A08, M05, B05, B06): Übergabe, Neuverbinden und Beenden. | M |
| C9 | ET-12, ET-13 | **Vergleich** (D01, D02, D05, D13–D19): Schnitt bei 10.000 und die ganze Ansicht samt angehakter Zeilen. | M |
| C10 | ET-14, ET-15 | **Meldung nach dem Zurücksetzen** (T04–T06) und „Stand zum Startpunkt öffnen“ (T07, T08). | M |
| C11 | ET-16 | **Maskierung auf Prod** (A06, K30, D17). | M |
| C12 | ET-17 | **`SubgraphCopyDialog`** (K27–K29, C02). | M |
| C13 | ET-18 | **Excel** (X03, X05, X08): Januar 1900, TIMESTAMP(9), Leerzeichen am Rand. | M |
| C14 | ET-19 bis ET-24 | Einzelne Werte, Warnungen auf Nebenwegen, Zustände des Diff-Tabs, Rest der Kopie. | K |
| C15 | ET | Unter Last wacklig, neu: `DisplayColumnSourceTests.On_a_slow_share…`, `AuditRulesTests.A_wrong_file_gives_a_few_errors_at_once`. | K |

**Schwach oder überflüssig:** `SubgraphCopyPlannerTests.Many_rows_go_in_blocks_and_a_copy_that_cannot_run_is_refused` prüft nur die Blöcke (Name); `DataRestoreTests.Rows_with_a_lob…` prüft „nicht gelesen“ nur für die Vergangenheit; `DataDiffTests.A_new_start_point_drops…` trifft das Verwerfen nicht mehr.

### Mutationstabelle

| Nr | Inv. | Bruch | Gefangen |
|---|---|---|---|
| N01 | 2 | BigNumber mit Punkt statt Komma | ja |
| N02 | 2 | TIMESTAMP nur auf ms, ohne Warnung | ja |
| N03 | 2 | CLOB-Vorschau gilt als ganzer Wert (Text/CSV) | ja |
| N04 | 2 | CLOB-Vorschau als ganzer Wert im INSERT | ja |
| N05 | 2 | Feld mit nur CR wird nicht gequotet | **niemand** |
| N06 | 1 | Warnungen des Writers fallen weg, wenn Namen scheitern | **niemand** |
| N07 | 1 | FromRows liest nach vollem Blatt weiter | niemand (gleichwertig oder zweite Sicherung) |
| X01 | 1 | eine Zeile zu viel im Excel-Blatt | ja |
| X02 | 2 | 16 Stellen als Zahl | ja |
| X03 | 2 | Datum Jan/Feb 1900 als Excel-Datum | **niemand** |
| X04 | 2 | gekürzter Zellentext ohne Warnung | ja |
| X05 | 2 | TIMESTAMP(8/9) als Excel-Datum ohne Hinweis | **niemand** |
| X06 | 2 | NaN/Infinity als Excel-Zahl | ja |
| X07 | 1 | AutoFilter hinter dem Blattende | niemand (gleichwertig oder zweite Sicherung) |
| H01 | 1 | HTML-Grenze um eine Zelle verschoben | ja |
| H02 | 2 | langer Text mit @ ohne Textformat (Formel) | **niemand** |
| H03 | 2 | HTML-Kopf nicht maskiert | ja |
| H04 | 2 | Zahlenspalte mit NULL in Markdown linksbündig | ja |
| H05 | 2 | Backslash in Markdown nicht maskiert | ja |
| H06 | 2 | < in Markdown nicht maskiert | ja |
| I01 | 3 | virtuelle Spalte im INSERT | ja |
| I02 | 3 | kein Hinweis auf & im Skript | ja |
| I03 | 3 | Hinweis auf neue Schlüssel bei der falschen Identity | ja |
| I04 | 3 | INTERVAL-Literale vertauscht | ja |
| I05 | 3 | Ergebnis lernt virtuelle Spalten nicht | ja |
| I06 | 3 | Infinity als Literal | **niemand** |
| V01 | 1 | Grenze der Werte um eins verschoben | ja |
| V02 | 1 | IN-Liste über 1000 (bis 2000) ohne Hinweis | ja |
| V03 | 1 | Grenze der Zellen um eine Zeile verschoben | ja |
| V04 | 2 | Zellen: kein Hinweis auf TIMESTAMP(9) | **niemand** |
| P01 | 2 | unbekannter Enum-Wert als Text statt Zahl | ja |
| F01 | 4 | temporäre Datei bleibt nach Fehler | ja |
| F02 | 4 | Export mit festem Namen datei.tmp | ja |
| F03 | 4 | kein Flush auf die Platte vor dem Verschieben | niemand (gleichwertig oder zweite Sicherung) |
| B01 | 4 | Abbruch meldet sich nicht (Statusleiste zeichnet nicht neu) | ja |
| B03 | 4 | Abbruch gilt sofort als hängend | ja |
| B04 | 4 | Schreiben/Commit während eines Exports nicht abgelehnt | ja |
| B05 | 4 | Beenden fragt nicht wegen laufender Exporte (CanExit) | **niemand** |
| B06 | 4 | Reconnect schließt die Session eines Exports | **niemand** |
| B07 | 4 | Zeitreise-Tab: hängender Export bietet die Workspace-Session an | ja |
| B08 | 4 | Lesen nach ausgegebenen Blöcken wird wiederholt (Zeilen doppelt) | ja |
| A01 | 1 | Ctrl+C: fehlende Zeilen nicht genannt | **niemand** |
| A02 | 1 | markierte Zeilen als Datei: fehlende nicht genannt | ja |
| A03 | 4 | Export aller Zeilen hält den Workspace nicht | **niemand** |
| A04 | 2 | Menü 'Als Tabelle kopieren' ohne Warnungen | **niemand** |
| A05 | 2 | Ctrl+C auf LOB-Vorschau: Ctrl+V fügt NULL ein | **niemand** |
| A06 | 8 | gescheiterter Namens-Lookup schreibt auf Prod Werte ins Log | **niemand** |
| A07 | 1 | Zahl der fehlenden Zeilen falsch | ja |
| A08 | 4 | alle Werte einer Spalte: Workspace nicht gehalten | **niemand** |
| A09 | 1 | Excel aller Zeilen mit unsichtbaren Spalten | ja |
| M01 | 1 | Anker nach der Lücke nicht verglichen | ja |
| M02 | 1 | Anker vor der Lücke nicht verglichen | ja |
| M03 | 1 | Zeilen ohne Schlüssel gelten immer als gleich | ja |
| M04 | 1 | Zeile hinter dem Bereich prüft nicht mehr | ja |
| M05 | 4 | ganze Spalten: Workspace nicht gehalten | **niemand** |
| M06 | 2 | markierte LOB-Zelle: Ctrl+V fügt NULL ein | ja |
| M07 | 1 | abgebrochenes Nachlesen endet ohne Meldung | ja |
| G01 | 1 | Ctrl+C mehrerer Zeilen ohne ausstehende Werte | **niemand** |
| G02 | 1 | Ctrl+C in Auswahl- statt Grid-Reihenfolge | **niemand** |
| G03 | 1 | Spaltenwerte: fehlende Zeilen nicht genannt | **niemand** |
| G04 | 2 | markierte Zahl mit Tausenderpunkten kopiert | **niemand** |
| G05 | 1 | SQL-Ergebnis: Ctrl+C in Auswahlreihenfolge | **niemand** |
| E01 | 1 | Markdown mit nicht gezeigten Spalten | **niemand** |
| E02 | 1 | 'Alle Zeilen' als CSV schreibt nur die markierten | **niemand** |
| E03 | 3 | INSERT aus dem Ergebnis ohne Identity-/virtuelle Angaben | **niemand** |
| E04 | 3 | ResultMenu ergänzt die Tabelle nicht | **niemand** |
| E05 | 4 | zweiter hängender Export bekommt keinen Knopf | **niemand** |
| K01 | 5 | Überschreiben auch bei nicht erzwungenem PK | **niemand** |
| K02 | 5 | Modus 'Überschreiben' ohne CanUpdate | ja |
| K03 | 5 | vorhandene Zeilen zusätzlich eingefügt | ja |
| K04 | 5 | UPDATE schreibt auch die Schlüsselspalten | ja |
| K05 | 5 | Zeilen im Kreis nur als Warnung | **niemand** |
| K06 | 5 | Tabellen im Kreis nur als Warnung | **niemand** |
| K07 | 5 | Zieltyp, den FerretSharp nicht schreibt, wird übernommen | **niemand** |
| K08 | 5 | Unique-Prüfung auch für vorhandene Zeilen (falscher Fehler) | **niemand** |
| K09 | 5 | LOB-Vorschau zählt als Unterschied | **niemand** |
| K10 | 5 | CHAR-Schlüssel mit Auffüllung nicht erkannt (vorhandene Zeile gilt als neu) | **niemand** |
| K11 | 5 | CHAR-Auffüllung zählt als Unterschied | **niemand** |
| K12 | 5 | TIMESTAMP in TIMESTAMP TZ ohne Umwandlung | **niemand** |
| K13 | 5 | virtuelle Zielspalte (NOT NULL) wird beschrieben | **niemand** |
| K14 | 5 | Ziel ist eine View: kein Fehler | **niemand** |
| K15 | 5 | Startzeilen per ROWID mit LOB-Vorschau | **niemand** |
| K16 | 5 | Eltern gefundener Eltern fehlen, wenn die Tabelle schon wartet | **niemand** |
| K17 | 5 | Grenze der Zeilen nur grob | **niemand** |
| K18 | 5 | Kopie sammelt LOBs nur als Vorschau | **niemand** |
| K19 | 5 | Konfliktmodi des alten Ziels gelten für das neue | **niemand** |
| K20 | 5 | abgewählte Eltern werden im Ziel nicht geprüft | **niemand** |
| K21 | 5 | Kopie in gesperrtes Ziel angeboten | ja |
| K22 | 5 | Kopie in gesperrter Session nicht abgelehnt | nur Integration |
| K23 | 5 | wiederholte Kopie kennt ihr Original nicht | nur Integration |
| K24 | 5 | überschriebene Zeilen nicht gezählt | nur Integration |
| K25 | 5 | abgebrochene Kopie bleibt halb in der Transaktion | **niemand** |
| K26 | 5 | Tabs des Ziels laden nach der Kopie nicht neu | **niemand** |
| K27 | 5 | 'Kopieren' während der Kopie noch einmal klickbar | **niemand** |
| K28 | 5 | abweichende Zeilen in der Vorschau nicht gezeigt | **niemand** |
| K29 | 4 | Lesen läuft nach dem Schließen des Tabs weiter | **niemand** |
| K30 | 8 | Fehler am Ziel wird der Quelle zugeschrieben (Prod-Maskierung) | **niemand** |
| D01 | 6 | 10.001 statt 10.000 Zeilen | **niemand** |
| D02 | 6 | Schnitt bei 10.000 Zeilen nicht gesagt | **niemand** |
| D03 | 6 | halb gelesene Zeile gilt als neu/gelöscht | ja |
| D04 | 6 | CLOB ohne Länge verglichen | ja |
| D05 | 6 | Diff meldet nie, dass mehr da ist | **niemand** |
| D06 | 6 | Ergebnis eines alten Startpunkts wird übernommen | niemand (gleichwertig oder zweite Sicherung) |
| D07 | 6 | Vergleich startet neben dem Zurücksetzen | **niemand** |
| D08 | 7 | Zurücksetzen startet neben einem Vergleich | **niemand** |
| D09 | 6 | Filter des Eintrags nicht angewendet | ja |
| D10 | 6 | neuer Startpunkt bricht den laufenden Vergleich nicht ab | niemand (gleichwertig oder zweite Sicherung) |
| D11 | 7 | Startpunkt ohne Datenbank gespeichert | ja |
| D12 | 7 | Vergleich läuft trotz fremdem Startpunkt weiter | niemand (gleichwertig oder zweite Sicherung) |
| D13 | 6 | nicht verglichene Spalten als normale gezeigt | **niemand** |
| D14 | 6 | abgeschnittener Vergleich ohne Hinweis | **niemand** |
| D15 | 6 | 'Vorher' zeigt den jetzigen Wert | **niemand** |
| D16 | 7 | alle statt der angehakten Zeilen zurückgesetzt | **niemand** |
| D17 | 8 | Fehlerdetails auf Prod ohne Maskierung | **niemand** |
| R01 | 7 | wieder eingefügte Zeile wird noch einmal zurückgeholt | ja |
| R02 | 7 | Zurücksetzen liest LOBs nur als Vorschau | ja |
| R03 | 7 | zu großer LOB damals nicht erkannt | ja |
| R04 | 7 | inzwischen gelöschte neue Zeile nicht als weg gezählt | ja |
| R05 | 7 | neue Zeile mit demselben Schlüssel nicht erkannt | ja |
| R06 | 7 | eigene Änderung des Nutzers wird überschrieben | ja |
| R07 | 7 | Zurücksetzen nicht mit Ctrl+Z rücknehmbar | ja |
| R08 | 7 | Zurücksetzen während der Workspace schreibt | ja |
| R09 | 7 | materialisierte View zurücksetzbar | **niemand** |
| R10 | 7 | virtuelle Spalte wird zurückgeschrieben | ja |
| T01 | 7 | Punkt mit gleicher SCN verworfen | ja |
| T02 | 7 | unbekannte Datenbank gilt als fremde | **niemand** |
| T03 | 7 | nach dem Lesen nicht erneut geprüft | ja |
| T04 | 7 | zu große Zeilen nicht genannt | **niemand** |
| T05 | 7 | verschwundene Zeilen nicht genannt | **niemand** |
| T06 | 7 | ausgelassene (schon geänderte) Zeilen nicht genannt | **niemand** |
| T07 | 7 | 'Stand zum Startpunkt': Punkt ohne Datenbank | **niemand** |
| T08 | 6 | 'Stand zum Startpunkt' ohne den Filter | **niemand** |
| T09 | 6 | Abbruch bei der Prüfung des Startpunkts läuft weiter | niemand (gleichwertig oder zweite Sicherung) |
| T10 | 7 | Zeilen landen im Tab eines anderen Workspaces | niemand (gleichwertig oder zweite Sicherung) |
| T11 | 7 | Werte damals aus der Gegenwart gelesen | ja |
| T12 | 7 | Enter nimmt eine Zeit in der Zukunft an | **niemand** |
| M08 | 1 | gescheitertes Nachlesen einer Lücke: die Zeilen bis dahin gelten als ganzer Bereich | **niemand** |
| A10 | 2 | Menü 'Wert kopieren' auf LOB-Vorschau: Ctrl+V fügt NULL ein | **niemand** |
| E06 | 1 | Menü der Markierung: Markdown kopiert die Tabelle | **niemand** |
| E07 | 1 | alle Werte einer Spalte: ausstehende Änderungen nicht genannt | **niemand** |
| G06 | 1 | markierte Zellen ohne ausstehende Werte kopiert | **niemand** |
| G07 | 1 | ganze Spalten: ausstehende Änderungen nicht genannt | **niemand** |
| G08 | 1 | 'alle Werte' aus nur noch teilweise geladenen Zeilen | **niemand** |
| S01 | 1 | Abfrage liefert andere Spalten: kein Abbruch | nur Integration |
| S02 | 1 | kurzer letzter Block fehlt im Export | nur Integration |
| C01 | 5 | getrennte Verbindung als Ziel angeboten | **niemand** |
| C02 | 4 | 'Abbrechen' im Dialog erreicht das Schreiben nicht | **niemand** |
| X08 | 2 | Leerraum am Rand von Texten in Excel verloren | **niemand** |
| X09 | 2 | Blattname mit Apostroph am Rand (Excel repariert die Datei) | ja |
| B02b | 4 | Abbruch nach dem Ende wirft (CTS entsorgt) | **niemand** |
| RD1 | 2 | markierte Zellen ohne Anführungszeichen (Tab/Umbruch im Wert) | ja |
| RD2 | 2 | markierte Zellen: LOB-Vorschau ohne Warnung | ja |
| D18b | 7 | Knopf 'Zurücksetzen' während Vergleich/Zurücksetzen aktiv | **niemand** |
| D12b | 7 | Startpunkt einer fremden Datenbank wird nur gemeldet, nicht verworfen | ja |
| D19 | 6 | Zähler der Liste ohne '…' bei Schnitt | **niemand** |
| K31 | 5 | Quelle ist eine View: kein Fehler | **niemand** |
| K32 | 5 | Kopie: nur gesperrt oder nur geändert genügt | ja |

## Teil D – Doku

| # | Vorschlag |
|---|---|
| D1 | ADR 0048 und `flashback.md`: Zurücksetzen entscheidet nach Vorhandensein, geänderte Zeilen bleiben liegen, bei Row Movement nur „geändert“; Protokoll WP-78 behauptet „seither geänderte Zeilen gezählt“, das stimmte nicht. |
| D2 | ADR 0047: `MINUS` und Zeitzonen; die bekannte Grenze des Startpunkts geht nur in eine Richtung. |
| D3 | ADR 0032: worauf ein Plan geprüft ist, Größengrenze für LOBs, Maskierung nach Quelle und Ziel. |
| D4 | `ui-menus.md`, `oracle.md`: Literale in Skripten (Zeilenumbruch, Länge), jede Datei über `AtomicFile`. |

## Entscheidungen des Nutzers (2026-12-24)

Der Auto-Modus fragt nicht nach; das hier war Geschmackssache oder eine Festlegung und stand als Vorschlag im PR. Der Nutzer hat alle zehn Punkte bestätigt, wie sie gebaut sind („Alle bestätigen“). Die Alternativen sind damit verworfen:

1. **Ablauf:** Grenzen, Invarianten und Blickwinkel in `flows.md`.
2. **A4:** Eine Zeile, die sich seit dem Vergleich geändert hat, bleibt liegen und wird gezählt. Alternative: nur die Spalten zurücksetzen, die der Vergleich zeigte.
3. **A3:** Bei Row Movement lassen sich nur geänderte Zeilen zurücksetzen. Alternative: nur warnen.
4. **A17:** Eine Kopie nimmt höchstens 200 MB an LOBs, ein einzelner höchstens 100 MB. Alternative: andere Grenze oder nur eine Warnung.
5. **A21:** Gerundete Werte sind eine Warnung, in einer Schlüsselspalte ein Fehler. Alternative: immer ein Fehler.
6. **A26:** Ein zweiter Export auf eine Datei, die gerade geschrieben wird, wird abgelehnt. Alternative: hinten anstellen.
7. **A27:** Während die Kopie schreibt, brechen „Abbrechen“, × und Esc sie ab und der Dialog bleibt offen. Alternative: Knöpfe sperren.
8. **A7:** Spalten, die die Zieltabelle nicht hat, fehlen im INSERT und stehen im Kopf. Alternative: das Kopieren ablehnen.
9. **A51:** Auch F5 hebt die Auswahl auf, nicht nur ein neuer Filter. Alternative: nach F5 dieselben Zeilen über ihren Schlüssel wieder markieren.
10. **IN-Liste einfügen (Code-Review):** Steckt in einem Wert ein Zeilenumbruch, wird die ganze Liste mit Hinweis abgelehnt. Alternative: den einen Wert auslassen.

## Anhang – Landkarte (Snapshot `33073a16`)
### Kern: Typen und Zustände
- `RowReader` (Delegat) → `RowExport.WriteAsync` → `IExportWriter` (`DelimitedExport.Writer`, `XlsxExport.Writer`: Stichprobe → gestartet → fertig) → `ExportSummary` (Rows, Warnings, Failures).
- `ExportNotation.Text` (eine Notation für CSV, Zwischenablage, Excel-Text), `ExportWarnings` (Skip, Read, Truncate, Note), `InsertExport.Literal` (INSERT und IN-Liste), `ExportColumn` (Raw / Present), `PresentedExport`, `CopiedTable` (Text, HTML, Markdown), `MarkdownText.Cell`.
- `ColumnValues` (Lines / InList / DistinctLines; TooMany, TooLong), `CellValues`, `CellCopies.RowsAsync` (geladen, Lücken nachgelesen, Anker davor/danach, `all`).
- `BackgroundRead` (läuft → Abbruch verlangt → hängt nach `CancelGrace` → beendet) in `BackgroundReads`; `AtomicFile.WriteExportAsync` (Ziel geprüft → Temp-Datei → verschoben / gelöscht).
- `SubgraphCopyDraft`: Choosing → Loading (Collect → Plan) → Planned → (Auswahl geändert) Choosing. `RowTraversal` → `RowGraph` → `SubgraphCopyPlanner` → `SubgraphCopyPlan` (Tables mit Existing/Differing, Issues) → `CopyWrite` (CopyInsert-Batches à 500, CopyUpdate) → eine `WriteAction` Kind `Copy`.
- `DataDiffState` (SCN, StartedAt, Entries, Database; im Workspace gespeichert) → `BuildDiff` → `DiffRead` → `DataDiff.Pair` → `TableDiff` → `DataDiffTab` (ResultsScn, Running, Restoring, Cancelling) → angehakte `DiffRow` → `DataRestore.ReadAsync` → `RestoreRow` → `ChangeTracker.Restore` → ausstehende Änderungen.
- `DatabasePoint` (SCN, Datenbank), `TimeTravelState`, `TimePoints.Mismatch`.

### Eintrittspunkte: hinaus
1. Ctrl+C, eine Zelle: `grid.js onCopyKey` → `OnCopy` → `ExportActions.CopyCellAsync` → `DelimitedExport.CellText` → `navigator.clipboard`; `ShellState.CellCopied` merkt den Text für Ctrl+V.
2. Ctrl+C, mehrere markierte Zeilen: `OnCopy` → `ExportActions.CopyRowsAsync` → `DelimitedExport.Build` (nur geladene Zeilen, fehlende in der Meldung).
3. Ctrl+C auf einer neuen Zeile: `OnCopyNewRow`.
4. Ctrl+C auf mit der Maus markiertem Text einer Zahl: `GridBase.OnCopyMarkedNumber` → `CellFormatter.WithoutGrouping`.
5. Ctrl+C auf markierten Zellen: `OnCopyCells` → `CellCopies.CopyAsync` → Bereich `RangeRowsAsync`/`RowsAsync`, eine Zelle `CopyOneAsync`, ganze Spalten `CopyColumnsAsync` (`ReadColumnAllAsync` / `ReadSqlAllAsync` / geladene Zeilen).
6. Kürzel „Als Tabelle kopieren“: `OnCopyRowsAsTable` → `CopyRowsAsTableAsync` → `PutTableAsync` (HTML bis 10.000 Zellen) → `ClipboardService`; mit Markierung wie 5 (`MarksCopy.Table`).
7. Kürzel „Spaltenwerte kopieren“: `OnCopyColumn` → `ColumnValueCopies.CopyRowsAsync`; mit Markierung wie 5.
8. Zellmenü, „Wert kopieren“ und „Als C#-Wert“: `ExportActions.CopyValueAsync` / `CopyTextAsync`; Formular: `FerretGrid.CopyValueAsync`.
9. Zellmenü, markierte Zellen: `MarkedCellsMenuItems` → Text, Tabelle, Markdown, IN-Liste (`CellCopies`).
10. Zellmenü, Export-Matrix, markierte Zeilen: Tabelle, Markdown, INSERT kopieren (`ExportMatrix` → `ExportActions.CopyTableAsync`/`CopyAsync`), im SQL-Ergebnis INSERT erst nach `ResultMenu` (`InsertExport.ForTable`).
11. Export-Matrix, markierte Zeilen speichern: CSV, Excel, Excel roh → `SaveRowsAsync` → `SaveFileAsync` → `RunInBackgroundAsync` → `AtomicFile.WriteExportAsync`; INSERT-Datei → `SaveAsync` → `FileSaveService.SaveTextAsync`.
12. Export-Matrix, alle Zeilen: `AllRowsExports.ForTable` / `ForResult` / `ForHeld` → `SaveAllRowsAsync` → `ReadAllAsync` / `ReadSqlAllAsync` → `ExecuteStreamingReaderAsync`, Namen über `NestedReader`.
13. Export-Matrix, Chips der Spalte (markierte Zeilen): `CopyColumnAsync` → `ColumnValues`.
14. Spaltenmenü, alle Werte (Zeilen, IN-Liste, verschiedene): `AllValueChips` → `ColumnValueCopies.CopyAllAsync` (Tabelle: `BuildColumnValues`, DISTINCT; Ergebnis: Abfrage noch einmal oder geladene Zeilen).
15. LOB-Dialog, „Speichern“: `LobEditorDialog` (Member um Zeile 466) → `SaveTextAsync`/`SaveBytesAsync`.
16. Statusleiste: `ExportStatus` – Fortschritt, Abbrechen, nach der Frist Session trennen (`ResetSession` bzw. Workspace).
17. Verlassen und Verlust: `WorkspaceLifecycle` (CanExit, GuardAsync, `CancelAsync` der Exporte), `WorkspaceEditing.TryBegin`/`RefusedByExport`, `AutoReconnect`, Verschieben eines Workspaces.

### Eintrittspunkte: über Verbindungen
18. Zellmenü „In andere Verbindung kopieren“: `GridContextMenu` → `TabView.OpenCopy` → `CopyTargets.Draft` → `SubgraphCopyDialog`.
19. Datensatz-Diagramm, markierte Zeilen: `RecordDiagramView.OpenCopyAsync` → derselbe Dialog.
20. Im Dialog: Ziel wählen, Kinder/Eltern an- und abwählen, Zeilen lesen (`CollectAsync` auf der Quelle, `PlanAsync` am Ziel), Konfliktmodus, Kopieren (`WorkspaceEditing.CopyAsync` → `WorkspaceManager.CopyAsync` → `OracleDataEditor.CopyCoreAsync`), Abbrechen, Session trennen, Schließen, Dispose.
21. Danach: Undo und Redo der Kopie (`OracleDataEditor` Redo → `CopyCoreAsync(redone)`), Tabs des Ziels laden neu.

### Eintrittspunkte: zurück in der Zeit
22. Vergleich starten (jetzt): `WorkspaceBar`-Knopf und -Menü, `DataDiffView` → `StartDataDiffAsync(null)` → `PointAsync` → `Reads.CurrentPointAsync`.
23. Vergleich ab Zeitpunkt: `AskDiffStart` → `TimePointDialog` → `StartDataDiffAsync(at)` → `PointBackAsync`.
24. Vergleichen: `CompareDataDiffAsync` (Workspace-Leiste, Menü, Diff-Tab); „Diesen Tab vergleichen“ (`TabBar`) → `CompareTabAsync`; „+ Tabelle“ → `AddToDataDiffAsync`. Alle → `CompareAsync` → `StillBelongsAsync` → je Eintrag `CompareOneAsync` → `ReadDiffAsync` → `Pair`.
25. Tabelle entfernen, Startpunkt verwerfen oder neu setzen, während verglichen wird.
26. Startpunkt aus der Workspace-Datei nach Neustart oder Profilwechsel.
27. Zeilen anhaken und „Auf Stand von … zurücksetzen“: `DataDiffView.RestoreAsync` → `WorkspaceLifecycle.RestoreAsync` → `ImportPendingAsync` → `DataRestore.ReadAsync` → `ChangeTracker.Restore` → Tab lädt neu.
28. „Stand zum Startpunkt öffnen“ (`OpenAtStart`) und Zeitreise (`TabBar`, `ShellActions` → `AskTimeTravel` → `TimeTravelAsync`) → `OpenTimeTravel`; wiederhergestellter Tab → `CheckTimeTravelAsync`.
29. Abbrechen und „Lese-Session aufgeben“ (`ResetReads`, `RequestResetRestore`), Tab schließen (`StopWork`), Workspace oder Verbindung schließen.
30. Export und Kopieren aus einem Zeitreise- oder beobachteten Tab (`TabData.Of`, `ResetOf`) – Wege 1 bis 14 auf einer anderen Session.

### Dateien, vollständig zu lesen (rund 7.800 Zeilen)
- `Core/Data/`: `RowExport`, `DelimitedExport`, `ExportNotation`, `XlsxExport`, `CopiedTable`, `ClipboardCell`, `DataDiff`, `DataDiffErrors`, `DataRestore`, `ChangeTracker.Restore`, `TimePoints` (.cs); `Core/MarkdownText.cs`; `Core/ClrModel/PresentedExport.cs`
- `Core/Query/`: `InsertExport`, `ColumnValues`, `CellValues`, `QueryBuilder.Diff` (.cs); `Core/IO/`: `AtomicFile`, `SuggestedFileName` (.cs)
- `Core/Relations/`: `SubgraphCopy`, `SubgraphCopyPlanner`, `CopyPreviewDiagram`, `RowTraversal`, `RowGraph`, `KeyGroups` (.cs)
- `UI/State/Export/*.cs`, `UI/State/Copy/*.cs`, `UI/State/Host/IClipboardService.cs`, `IFileSaveService.cs`, `UI/State/Tabs/DataDiffTab.cs`, `UI/State/Workspaces/`: `DataDiffRows`, `TimeChoice`, `WorkspaceLifecycle.DataDiff`, `.TimeTravel`, `.PendingImport` (.cs)
- `UI/Components/Grid/`: `ExportMatrix`, `MarkedCellsMenuItems`, `AllValueChips`, `SubgraphCopyDialog` (.razor); `UI/Components/Shell/`: `DataDiffView`, `DataDiffCounts`, `TimePointDialog`, `ExportStatus` (.razor); `UI/Components/Sql/ResultMenu.razor`
- `App/Services/`: `ClipboardService`, `FileSaveService` (.cs)

### Geteilte Dateien, nur die genannten Teile vollständig (rund 1.800 Zeilen)
- `Core/Query/QueryBuilder.cs`: `ProjectionOf`, `BuildSelectAll`, `BuildColumnValues`, `Select`, `BuildRowsByKeys`, `KeyIn`, `From`, SCN-Konstanten
- `Core/Oracle/OracleDataAccess.cs`: `ReadAllAsync`, `ReadColumnAllAsync`, `ReadSqlAllAsync`, `ReadBlocksAsync`, `ReadSqlRow`, `CurrentPointAsync`, `PointBackAsync`, `UndoReachAsync`, `ReadDiffAsync`, `ReadByKeysAsync`, `ReadRow`, `ReadValue`, `ReadExact`; `OracleSession.Streaming.cs` (ganz); `OracleSession.Transactions.cs`: `ExecuteNonQueryAsync(BatchSpec)`; `OracleParameters.cs` (Batch); `OracleDataEditor.cs`: `CopyAsync`, `CopyCoreAsync`, Redo einer Kopie; `Core/Data/DataEditing.cs`: `CopyStep` … `WriteAction`; `Core/Query/DmlBuilder.cs`: `InsertBatch`, `Lock`, `Update`
- `Core/Oracle/OracleTypeMapper.cs`: `ValuesEqual`, `EditText`, `Parse`, `IsEditableType`, `IsEditableValue`, `IsLob`; `Core/Data/DataModel.cs`: `RowKey`, `RowData`, `LobValue`, `DiffRead` und die Lese-Interfaces; `ColumnCategories`; `OracleLiteral`; `SqlComment`
- `Core/Connections/ReadSession.cs`: `ReadAsync`, `CurrentPointAsync`, `AsOf`, `Reset`; `ReadSessionData.cs`; `Core/Workspaces/WorkspaceManager.cs`: `GetDataAsync`, `CopyAsync`, `SetDataDiff`; `Workspace.cs`: `DataDiffState`, `DataDiffEntry`, `TimeTravelState`
- `Core/Display/DisplayNames.cs`: `Fresh`, `Copy`, `FillAsync`, `NameOf`, `Shows`
- `UI/Components/Grid/FerretGrid.razor`: Zeilen 853–860, 1225–1360 (Kopieren, `Marked`, `ReadRowsAsync`); `UI/Components/Sql/SqlResultGrid.razor`: 560–745; `UI/Components/Grid/GridBase.cs`: Kopieren; `UI/wwwroot/js/grid.js`: 1212–1290; `UI/wwwroot/js/dom.js`: `copyText`; `UI/State/Grid/SqlResultPresentation.cs`: `ExportColumns`; `UI/State/Tabs/TabData.cs`; `UI/Components/Grid/GridContextMenu.razor`: Export-Teile; `UI/Components/Grid/TabView.razor`: `OpenCopy`; `UI/Components/Schema/RecordDiagramView.razor`: `OpenCopyAsync`; `UI/Components/Grid/LobEditorDialog.razor`: Speichern
- `UI/State/Workspaces/WorkspaceEditing.cs`: `TryBegin`, `RefusedByExport`; `WorkspaceEditing.Undo.cs`: `CopyAsync`, Redo; `WorkspaceLifecycle.cs`: `ResetReads`, `RequestResetRestore`, Exporte beim Verlassen; `UI/State/Shell/ShellState.Tabs.cs`: `OpenDataDiff`, `OpenTimeTravel`, `OpenTableIn`; `ShellState.CellCopied`

### Tests dazu
`Core.Tests`: `ClipboardCellTests`, `CopiedTableTests`, `DataDiffTests`, `DataRestoreTests`, `ExportTests`, `RowExportTests`, `XlsxExportTests`, `CellValuesTests`, `ColumnValuesTests`, `QueryBuilderTests.Diff`, `RowTraversal*Tests`, `RelationGraphTests`, `SubgraphCopyPlannerTests`, dazu Tests zu `ChangeTracker` und `AtomicFile`. `UI.Tests`: `ExportStatusTests`, `SubgraphCopyTests`, `AllRowsExportsTests`, `ExportActionsTests`, `ExportTextsTests`, `DataDiffTests`, `TimeTravelTests`, dazu `CellCopies`/`ColumnValueCopies` und `BackgroundReads` (suchen). `Integration.Tests`: `DataDiffTests*`, `InsertExportTests`, `SubgraphCopyTests`, `RowExportTests`.

### Von den Agenten ergänzt
- „In den markierten Werten“ filtern (`CellFilters.MarkedAsync`) und Füllen (`GridEditing`) nutzen dieselben `RangeRowsAsync`/`RowsAsync`.
- `ConnectionExportDialog` und `DdlDraftPanel` nutzen dasselbe `SaveTextAsync` wie das INSERT-Skript.
- „Mermaid kopieren“ im Datensatz-Diagramm trägt Schlüssel und Anzeigewerte hinaus.

### Nicht gelesen
Von keinem Agenten vollständig: `DisplayNames`, `GridContextMenu.razor`, `RecordDiagramView.razor`, `TabView.razor`, `LobEditorDialog.razor`, `grid.js` und `QueryBuilder.cs` außer den genannten Teilen, `RecordMermaid`. Frühere Reviews und Protokolle wurden überwiegend durchsucht, nicht ganz gelesen.
