# Tiefen-Review Leseweg 3.83.0 (2026-12-23)

Auftrag des Nutzers (2026-12-23): `/deep-review` mit „Schlag was vor“, dann „Leseweg“ und zu Grenzen, Invarianten und Blickwinkeln „Passt so, starten“. Der Ablauf wurde noch nie vollständig gelesen. Er umfasst die Zeilen eines Tabellen-Tabs, vom Filter über SQL und Binds bis zur gezeigten Zelle; Ergebnisse von SQL-Editor und LINQ-Konsole sowie Kopieren und Export sind eigene Abläufe für später.

Zuerst entstand eine **Landkarte** (Anhang): 27 Eintrittspunkte, rund 7.000 Zeilen vollständig, dazu etwa 3.500 aus geteilten Dateien. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `4db8e62e` (3.83.0 plus Unreleased mit R13 bis R15):
- **RD** – Daten
- **RS** – Zustand und Wettläufe
- **RG** – Sperren, Prod, Sicherheit
- **RT** – Tests, mit einer Mutations-Stichprobe in einer eigenen Kopie

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgestellt** = ein Test, der nur für das Review existiert, zeigt das falsche Verhalten (rot auf dem heutigen Code; liegt für R16 im Scratchpad). **Im Grid nachgestellt** = das echte `grid.js` mit AG Grid 36.2 in Edge ohne Fenster, die .NET-Seite nachgebaut; nicht in der laufenden App. **Gemessen** = gegen Oracle 23 in einem eigenen Container. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten.

**Stand:** Entscheidungen des Nutzers am Ende; umgesetzt als R16 (Branch `wp/r16-review-read-path`, Protokoll `docs/work-packages/r16-review-read-path.md`, Release 3.84.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-23) | Ergebnis |
|---|---|---|
| 1 | Das Grid zeigt genau die Zeilen, die Filter, Sortierung und Zeitpunkt meinen, auch über Blockgrenzen | hält nicht: **A1**, A5, A6, A16; Rand A18, A24. Die Bedeutung der Operatoren und die Ordnung bei Tabellen halten |
| 2 | Eine Zelle zeigt den Wert der Datenbank, oder man sieht, dass nicht | hält nicht: A15; Rand A14, A19, A22. Kürzungen sind sonst überall erkennbar |
| 3 | Was der Tab über seine Zeilen sagt, gehört zu ihnen; nicht Anwendbares wird abgelehnt, nie umgedeutet | hält nicht: **A2**, A4, A7, A10–A13; Rand A17, A20, A21, A26, A28 |
| 4 | Die letzte Anfrage gewinnt; nach Fehler und Abbruch sagt es der Tab; jedes Lesen ist abbrechbar | Verspätetes ändert nichts (hält). Fehler, Abbruch und Ausweg nicht: A5, A7, A8, A9; Rand A23, A25 |
| 5 | Lesen ändert nichts: Lesesperre, Binds, Namen, richtige Session, Ausstehendes bleibt, kein Wert im Prod-Log | Lesesperre, Binds, Namen: hält auf allen Wegen. Nicht: A3 (Wert auf fremder Zeile), A14 (Session); Rand A27 |

A1, A2, A4, A5, A6 und A7 haben eine gemeinsame Wurzel: Den Stand der Abfrage halten AG Grid, `RowBlocks` und einzelne Felder am `TableTab` getrennt, und `startRow == 0` steht für „neue Abfrage“ (B1).

## Ohne Befund geprüft (Auszug)

- **Lesesperre:** Jeder Leseweg geht durch `GuardReadOnly`; keine Umgehung der SQL-Bedingung gefunden (Kommentare, Hints, `q'[…]'`, gequotete Namen, Klammern, Binds, Zeilenumbrüche). `WhereCondition` und die Lesesperre nutzen denselben Tokenizer; nichts gefunden, was die eine durchlässt und die andere ablehnt.
- **Operatoren je Spaltentyp:** CHAR/NCHAR mit Auffüllung, national gebundene Typen, NUMBER und FLOAT bis 28 Stellen, DATE und TIMESTAMP(0–7), TSTZ, TSLTZ, RAW, ROWID, NICHT-Gruppen mit NULL, mehr als 1000 IN-Werte. SQL-Bedingung und Filterzeilen meinen dasselbe.
- **Ordnung bei Tabellen:** PK nur bei `ENABLED` und `VALIDATED`, sonst ROWID; genau 500 Zeilen enden richtig.
- **Kürzungen:** Text über 1000 Zeichen, RAW über 32 Byte, LOB-Vorschau und leerer CLOB sind erkennbar.
- **Wettläufe:** `PageLoads` verwirft verdrängte Blöcke, auch neben einem Sortierklick; ein Zählen nach neuem Filter setzt keine alte Zahl; `TabLink`, `FollowDelay`, `RowFocus` und die Runden des Beobachtens halten.
- **Sessions:** Zeitreise liest auf der Lese-Session `AS OF SCN`, Beobachten auf der Watch-Session, sonst die des Workspaces (Lücke: A14). Ausstehende Änderungen überleben jedes Neuladen im `ChangeTracker`.
- **Sicherheit, Quelle bis Senke:** Links (32 KB, 50 Zeilen, 1.000 Werte), Vorlagen, Workspace-Dateien (`FromFile` repariert), Agenten-Filter, Namen und Kommentare aus der Datenbank (`textContent`/`title`, kein `innerHTML` mit fremdem Text). Lücken: A10, A12, A17.
- **Log auf Prod:** Grid und Fußzeile schreiben nur Zahlen und Tabellennamen, `QueryValidationException` wird nicht geloggt, der Meldungsverlauf maskiert abgelehnte Werte. Lücken: A10, A27.

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | RS2, RD1 | `UI/wwwroot/js/grid.js:1499, 1604`, `UI/Components/Grid/FerretGrid.razor:469, 1073` | **Nach einem Neuladen fehlen Zeilen, wenn die Tabelle über eine Blockgrenze wächst.** `refreshInfiniteCache` behält Zeilenzahl und „Ende bekannt“; meldet .NET danach „Ende unbekannt“ (`-1`), ändert AG Grid nichts.<br>Szenario: Der Tab zeigt alle 10 Zeilen. Im SQL-Editor ein `INSERT … SELECT` mit 1.000 Zeilen: Das Grid zeigt weiter 10 und lässt sich nicht weiterscrollen, die Fußzeile sagt „≥ 500“. Ebenso nach dem Schreiben neuer Zeilen (495 → 505), nach Rollback eines `DELETE` und nach „Zeilen zählen“. Beobachten: Wächst ein Protokoll über Zeile 500, kommt nie wieder eine neue Zeile, die Fußzeile sagt weiter „beobachtet“.<br>F5 heilt es. Vorschlag: nach dem Block das Ende im Grid wieder öffnen (`setRowCount(…, false)`), gerechnet in B1. | im Grid nachgestellt (10 → 1.010, 495 → 505, 800 → 1.300) |
| A2 | RS1, RD2, RG | `FerretGrid.razor:1062-1063, 1073`, `grid.js:1618, 663-680`, `UI/Components/Grid/TabFooter.razor:21` | **Die Fußzeile nennt eine falsche Zeilenzahl als „alle geladen“.** AG Grid behält die Zeilenzahl des vorigen Filters. Springt der Scrollbalken ans Ende, kommt ein leerer Block; .NET liest daraus „das Ende ist hier“, und `Math.Max` nimmt die Zahl nie zurück.<br>Szenario: 3.000 Zeilen geladen oder gezählt, Filter mit 700 Treffern, ans Ende ziehen: „2.500 Zeilen“, dauerhaft; „Zählen“ ist dann ausgeblendet. Bei 150.000 gezählten Zeilen: „149.500“ und 300 Abfragen nacheinander. Ebenso beim Wiederherstellen einer Scrollposition hinter dem Ende (Zeile 20.000 bei 3.000 Zeilen: „20.000“, 37 Abfragen).<br>Formular, Export-Überschrift, Beobachten und „ganze Spalte füllen“ übernehmen die Zahl. Vorschlag: B1; vor dem Leeren `setRowCount(1, false)`; ein leerer Block heißt nur „Ende ≤ hier“. | im Grid und im bUnit-Test nachgestellt |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A3 | RG1 | `UI/Components/Grid/TabView.razor:408-418, 953-958, 1088-1129`, `UI/State/Grid/GridEditing.cs:209, 284, 396` | **„Wert setzen …“ und das Zellmenü treffen nach einem Neulesen fremde Zeilen.** Beide halten Zeilennummern, nicht Schlüssel. Tab-Kommandos schließen nur das Zellmenü, ein verknüpfter Tab schließt keins von beiden (Rest von 3.44.0, A3).<br>Szenario: Verknüpfter Tab im eigenen Fenster, Zeilen markiert, „Wert setzen …“ offen. Im Hauptfenster eine andere Zeile anklicken: Der Tab liest die Zeilen eines anderen Elternsatzes, „Setzen“ schreibt den Wert ausstehend auf diese. Ohne zweites Fenster: Ein Skript desselben Workspaces endet und lädt neu, während der Dialog offen ist. „Zeilen löschen“ geht genauso. Sichtbar ist es an der gelben Markierung vor dem Schreiben.<br>Vorschlag: `RowKey` statt Nummer tragen und beim Anwenden auflösen, sonst „Zeile nicht geladen“; der LOB-Dialog zeichnet nach dem Speichern ebenso nur die Zeile mit dem Schlüssel. | nachgeprüft |
| A4 | RS3, RT | `FerretGrid.razor:469`, `TabFooter.razor:29` | **Die gezählte Gesamtzahl überlebt Schreiben, Commit, Rollback und Beobachten.** 10.000 gezählt, 300 gelöscht und committet: weiter „10.000 insgesamt“, auch im Formular. Beim Beobachten stammt sie aus der anderen Session. Ein Zählen, das beim Neuladen noch läuft, trägt danach die alte Zahl ein.<br>Vorschlag: `ReloadAsync` verwirft Zahl und laufendes Zählen. | nachgestellt |
| A5 | RS4 | `FerretGrid.razor:1049, 1066`, `grid.js:1495` | **Ein gescheiterter oder abgebrochener Block bleibt leer oder veraltet, und die Meldung verschwindet.** AG Grid fragt ihn nie wieder an, der nächste Block löscht `Error`.<br>Szenario: Nach dem Zählen zu Zeile 700, „Abbrechen“, weiterscrollen und zurück: 500 leere Zeilen ohne Hinweis. Nach einem Rollback mit drei Blöcken beendet „Abbrechen“ nur einen; er zeigt weiter die zurückgerollten Werte.<br>Vorschlag: gescheiterte Blöcke merken, die Meldung erst löschen, wenn keiner offen ist, beim Wiederanzeigen neu anfragen. | im Grid und im bUnit-Test nachgestellt |
| A6 | RS5 | `FerretGrid.razor:1008-1018`, `Core/Data/Snapshots.cs:16`, `Core/Oracle/OracleDataAccess.cs:39-42` | **Zurück an den Anfang nach mehr als 40 Blöcken gilt als neue Abfrage.** AG Grid liest nur Block 0 nach und behält die übrigen; .NET verwirft alle Rohzeilen: Rechtsklick und Kopieren ab Zeile 501 tun nichts, Bearbeiten sagt „Zeile nicht geladen“, die Fußzeile fällt auf „≥ 500“. Im gesperrten Workspace beginnt ein neuer Snapshot, ohne den Hinweis, den Invariante 1 verlangt.<br>Vorschlag: „Neue Abfrage“ ausdrücklich melden statt aus Zeile 0 abzuleiten (B1); Block 0 bleibt im Snapshot. | im Grid und im bUnit-Test nachgestellt |
| A7 | RS7 | `UI/State/Grid/PageLoads.cs:72`, `FerretGrid.razor:482-496` | **Nach F5 oder einem Filter während eines langsamen Ladens sagt der Tab nicht, dass er lädt.** Das Panel verschwindet, der neue Block wird erst gefragt, wenn der alte Aufruf zurück ist; so lange steht die Zahl der alten Abfrage da. Über ein stilles VPN bis zum Schließen der Session; der einzige Ausweg steht in der Statusleiste, im eigenen Tab-Fenster gar keiner.<br>Vorschlag: `GetRows` antwortet beim Verdrängen sofort; dann wartet das neue Laden sichtbar mit „Abbrechen“ und „Session trennen“. | nachgeprüft |
| A8 | RS6 | `TabView.razor:67, 480-525, 787` | **Scheitert das Lesen der Struktur, lässt es sich im Tab nicht wiederholen.** Der Knopf fehlt, F5 tut nichts, ein Klick im Explorer zeigt denselben Tab. Es hilft nur Schließen und Öffnen; der Detailbereich kann es schon.<br>Vorschlag: F5 und ein Knopf „Erneut versuchen“ laden die Struktur neu. | nachgeprüft |
| A9 | RS8 | `GridEditing.cs:266` | **Das Nachlesen beim Füllen, Entf, Ctrl+D und Einfügen ist weder sichtbar noch abbrechbar** (`CancellationToken.None`). Über ein stilles VPN hängt der Workspace, ohne dass „Session trennen“ erscheint. Kopieren macht es seit 3.54.0 A5 richtig.<br>Vorschlag: derselbe Weg über `RangeRowsAsync`. | nachgeprüft |
| A10 | RG2 | `Core/Query/ValueInput.cs:140-142` | **Ein Filter mit fremden Ziffern im Offset macht den Tab dauerhaft unbrauchbar.** `\d` nimmt alle Unicode-Ziffern, `int.Parse` nicht: Ausnahme statt Meldung, ErrorBoundary, und der Filter steht in der Workspace-Datei – auch nach dem Neustart. Weg: Link (nach Bestätigung), Vorlage, Agent, Tippen; nur Spalten mit Zeitzone. Auf Prod steht das Fragment im Log. Gleiches Muster wie 3.83.0 A3 und A15.<br>Vorschlag: `[0-9]` und `TryParse`. | nachgestellt |
| A11 | RD3 | `ValueInput.cs:26-29`, `Core/Query/Filtering.cs:360` | **Eine Zahl mit mehr als 28 Nachkommastellen wird still gerundet.** `decimal.TryParse` lehnt nur zu große Zahlen ab. Den angezeigten Wert von `1/3` kopieren und danach filtern: 0 Zeilen ohne Hinweis; `0,00…01` wird 0. Derselbe Parser rundet beim Tippen in eine Zelle.<br>Vorschlag (Frage 3): als `BigNumber` binden, das kann `OracleParameters` schon; in der Zelle ablehnen. | nachgestellt |
| A12 | RG3, RD6 | `UI/State/Tabs/TableTab.cs:35-43`, `Core/Query/FkNavigation.cs:153`, `Core/Links/TableLink.cs`, `Core/Agent/AgentToolbox.Data.cs` | **Filterleiste und Grid meinen Verschiedenes, wenn ein Wert Leerzeichen am Rand oder ein `;` in einer Liste hat.** Die Leiste kürzt und trennt, das Grid liest den genauen Wert.<br>Szenario: FK-Sprung mit dem Schlüssel `'AB '` zeigt die richtige Zeile. Eine zweite Filterzeile dazu, anwenden: jetzt gilt `'AB'`, das Grid zeigt andere oder keine Zeilen. „SQL“ zeigt schon vorher den falschen Filter. Ebenso Link, Vorlage von Hand und Agent (`["A;B"]` wird zu zwei Werten).<br>Vorschlag: `FilterRow` behält den genauen Wert, bis der Nutzer tippt. | nachgestellt |
| A13 | RG4, RD13 | `UI/wwwroot/js/dom.js:56-72`, `Core/Query/PastedList.cs:21-27, 160` | **Eingefügte Listen werden still zu anderen Werten.** Kann .NET den Text nicht als Liste lesen, fügt das Feld ihn roh ein, und der Browser streicht die Umbrüche: `A;B⏎C` wird „A“ und „BC“, zwei Excel-Spalten werden ein Wert. Funktionen zählen nur mit ihrem ersten Text: `UPPER('abc')` wird `abc`, `TO_DATE('03.04.2026','MM.DD.YYYY')` der 3. April statt des 4. März.<br>Vorschlag: mehrzeiligen Text, der keine Liste ergibt, mit Grund ablehnen; nur `TO_DATE`, `TO_TIMESTAMP(_TZ)` und `HEXTORAW` mit passendem Format annehmen. | nachgestellt (Funktionen), sonst nachgeprüft |
| A14 | RG5 | `FerretGrid.razor:342-359` | **Ein beobachteter Audit-Tab liest die Hervorhebung auf der falschen Session.** Die Zeilen kommen von der Watch-Session, der Vergleich mit der Vorversion von der des Workspaces: Auf Prod fehlen dort die neuen Zeilen, sie bleiben unmarkiert; freigeschaltet zählen eigene, nicht committete Versionen mit.<br>Vorschlag: `TabData.GetAsync` wie überall; Architekturtest dazu. | nachgeprüft |
| A15 | RD4 | `grid.js:587`, `Core/Data/CellFormatter.cs:169` | **Leerraum in Texten ist unsichtbar.** `'AB  12'` und `'AB 12'` sind im Grid gleich breit, ebenso `' AB'` und `'AB'`; `'   '` sieht aus wie eine leere Zelle, Tab und geschützte Leerzeichen wie ein Leerzeichen. Der abgetippte Filter findet dann nichts.<br>Vorschlag (Frage 2): Leerraum erhalten, Tab und Steuerzeichen als Zeichen wie heute `⏎`, Leerzeichen am Rand gedämpft als `·`, bei CHAR ohne die Auffüllung. | im Grid gemessen (gleiche Breite) |
| A16 | RD5 | `Core/Query/QueryBuilder.cs:551-567` | **Beim Blättern in Views ohne Schlüssel fehlen Zeilen, andere kommen doppelt.** Zur eindeutigen Ordnung zählen nur sortierbare Spalten; unterscheiden sich Zeilen nur in einem LOB, ordnet Oracle sie bei jeder Seite anders.<br>Gemessen: View mit 20.000 Zeilen, drei verschiedenen Werten und einem CLOB, in Blöcken zu 500 gelesen: 20.000 Zeilen, davon nur rund 3.500 verschiedene. Das ist der Extremfall; im Alltag trifft es die Zeilen, die sich in allen übrigen Spalten gleichen (Protokoll-View mit gleicher Zeit und Stufe). Bei TSTZ mit gleichem Zeitpunkt und anderem Offset ist es dieselbe Lücke (gelesen).<br>Eine View mit deklariertem, aber doppeltem Schlüssel wird ebenso nur nach ihm sortiert; das ließ sich bei 20.000 Zeilen nicht nachstellen.<br>Vorschlag (Frage 5): bei Views die LOB-Vorschau, die Länge und den Offset an die Sortierung anhängen, auch hinter einen deklarierten Schlüssel. | gemessen |

### Klein

| # | IDs | Befund |
|---|---|---|
| A17 | RG6, RD-V1 | Eine eingefügte Liste, Vorlage oder Workspace-Datei hat keine Obergrenze. Gemessen, beim ersten Lesen: 5.000 Werte 0,7 s, 10.000 3 s, 20.000 10 s, 65.000 zwei Minuten; 66.000 scheitern mit ORA-16951, die Session lebt weiter. → Grenze von 10.000 Werten über alle aktiven Zeilen in `QueryBuilder.Validate`, mit Meldung. |
| A18 | RD7 | FK-Sprung, Verknüpfung, Detailbereich und Zeilen-Link über TIMESTAMP(8/9) finden still nichts, weil der gelesene Wert nur sieben Stellen hat (nachgestellt). → `FkNavigation.FilterValue` lehnt ihn ab wie `CellFilters`. |
| A19 | RD8 | Beobachten übersieht einen geänderten Zeitzonen-Offset bei gleichem Zeitpunkt (`RowWatch.cs:121`, nachgestellt). → `OracleTypeMapper.ValuesEqual`. |
| A20 | RD9 | Sekundenbruchteile im Filter auf DATE fallen still weg: `= 01.02.2026 10:00:00,5` findet 10:00:00 (gemessen). → ablehnen. |
| A21 | RD10 | Zahlen: NUMBER(10,-3) zeigt `324.000`, abgetippt wird daraus 324 (`OracleTypes.cs:163` kennt nur Scale 0); `12.34,5` wird 1234,5 (beides nachgestellt). → Scale ≤ 0; lose Tausenderpunkte ablehnen. |
| A22 | RD12 | Ein Datum vor Christus in einem TIMESTAMP(8/9)-Schlüssel macht die Tabelle unlesbar (`OracleDataAccess.cs:552, 670`; gemessen). Lücke im Fix 3.83.0 A5. |
| A23 | RS9 | Bricht nicht der Nutzer ab, sondern die Datenbank (ORA-01013) oder eine aufgegebene Lese-Session, ist das Grid leer, ohne Meldung (nachgestellt). → Text wie beim Abbrechen. |
| A24 | RS10 | `OracleDataAccess.cs:63` liest den Snapshot-Stand nach dem Freigeben des Gates; ein zweiter Tab desselben gesperrten Workspaces kann ihn ersetzt haben. Dann fehlt der Hinweis auf den Wechsel. (Verdacht, sehr kleines Fenster) → im Gate festhalten. |
| A25 | RS11 | Wird das Grid während des Aufbaus geschlossen, startet `FerretGrid.razor:143` noch eine Schleife des Beobachtens, die niemand stoppt. Sie liest nichts, hält aber die Komponente. → nach dem Erzeugen prüfen. |
| A26 | RG7 | „Zeitreise …“ liest Filter und Sortierung erst nach dem Warten auf den Zeitpunkt (`WorkspaceLifecycle.TimeTravel.cs:99-108`): Wird inzwischen eine SQL-Bedingung angewendet, zeigt der neue Tab die ganze Tabelle. → vor dem Warten festhalten. |
| A27 | RG8 | Auf Prod behält das Log bei einem Fehler gequotete Namen und Kommentare der SQL-Bedingung: `NAME = "Mustermann"` (doppelte statt einfacher Anführungszeichen) steht mit ORA-00904 im Log (nachgestellt). → Frage 4. |
| A28 | RG9 | Ein Link mit Sortierung nach einer Spalte, die es hier nicht gibt, verliert sie ohne Meldung; Vorlagen sagen es. → dieselbe Meldung. |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | RS, RD | **Eine Klasse für den Stand der geladenen Zeilen**, etwa `LoadedRows` neben `PageLoads`: neue Abfrage oder Neuladen, Seite gekommen, Seite gescheitert, gezählt. Sie liefert Zeilenzahl, „alle geladen“, offene Fehler und das Ende für `grid.js`; `FerretGrid`, Fußzeile, Formular, Beobachten und Füllen fragen nur sie. Ohne Datenbank testbar. Behebt A1, A2, A4, A5, A6 und Teile von A7. | M |
| B2 | RD | **Ein Ort für „Zellwert → Filtertext oder Grund“:** `CellFilters.TextOf` in den Core, FK-Sprung, Link und Verknüpfung nutzen ihn. Behebt A18, stützt A12. | S |
| B3 | RD, RG | **Eine Prüfung „passt genau in decimal“** für Lesen (`ToNumber`) und Tippen (`ValueInput`). Trägt A11, A21. | S |
| B4 | RT10 | Die Antwort auf `GetRows` und der Zelltext als reine Funktionen neben `gridSort.js`, geprüft mit `node:test`. Trägt A1, A5, A15. | S |

## Teil C – Tests

Mutations-Stichprobe: 143 Läufe (140 Brüche, 3 Sonden, bei denen die Methode sofort wirft), je gegen Core.Tests (4659) und UI.Tests (1960). **83 fängt ein Test, 60 keiner.** Von den 60 sind zwei ohne Wirkung und acht fängt ein Integrationstest (gelesen, nicht gelaufen). Die Lücke sitzt in der Verdrahtung, nicht in den Regeln:

| Schicht | gefangen | nicht gefangen |
|---|---|---|
| Core | 48 | 20 |
| UI, `State/` | 31 | 6 |
| Komponenten (`.razor`, `GridBase`) | 3 | 31 |
| JavaScript | 1 | 3 |

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | RT1, RT11 | **M, zuerst** Kein Test ruft `FerretGrid.GetRows`: Die Methode darf immer werfen, und alles bleibt grün. Unbemerkt blieben falscher Filter, vertauschte Sortierung, verspätete Blöcke, fehlende ausstehende Änderungen. → `FerretGridReadTests` (bUnit); acht Tests liegen vor, drei grün, fünf zeigen A2, A4, A5, A6, A23. |
| C2 | RT2 | **M** Anwenden, SQL-Bedingung, F5 und Neuladen in `TabView` ohne Test, auch der Fix 3.44.0 A20 (altes Zählen nach neuem Filter). → Fälle in `TabViewTests`, die Aufrufe an `grid.js` zählen. |
| C3 | RT3, RT4 | **M** NICHT-Gruppe aus gemischten Bedingungen; View ohne Schlüssel mit eigener Sortierung. `View_without_key_can_be_paged` liest nur eine Seite und kann nicht scheitern. |
| C4 | RT5 | **M** Fußzeile: Zählen mit SQL-Bedingung und Link; der Hinweis auf einen ersetzten Snapshot. |
| C5 | RT6 | **M** Filterleiste: Zeile entfernen, Vorlage einpassen und anhängen; letzte Tasten der SQL-Bedingung. |
| C6 | RT7 | **M** Beobachten: angehängte Zeile bei gescrolltem Tab (die Attrappe liefert `HeldEnd` immer null); neuer Snapshot je Runde. |
| C7 | RT8, RT9 | **M** Werte: 29 Stellen, TIMESTAMP(7), gekürztes RAW, einzelnes CR; `Validation_takes_thousands_separators…` prüft „324.322“, das auch ohne die Regel gilt → „1.234.567“. |
| C8 | RT10 | **M** `grid.js`: gescheiterter Block, NULL, Leeren bei F5 (mit B4, sonst E2E). |
| C9 | RT12 | **K** Rest der Stichprobe: Detailbereich liest nach einer Bewegung, `AS OF` in der SQL-Anzeige, „zwischen“ ohne Obergrenze, `Snapshots` („stays noticed“ kann nicht scheitern), Zellfilter in der Zeitreise, überzählige Werte aus einer Datei, `AS OF` nach ORA-01555. |
| C10 | RT13 | **K** Die Lesesperre im Reader sichert nur ein Integrationstest; `Session_runs_statements_only_through_the_guarded_reader` vergleicht nur Namen. |
| C11 | RT14 | **K** Zwei Tests wackeln unter Last: `SqlConditionsTests.A_statement_with_tens_of_thousands…` (Grenze 3 s, gemessen 3,5 s) und `SqlViewScriptFileTests.A_file_changed_on_disk…` (Datei in Benutzung). |
| C12 | – | Regressionstests für die nachgestellten Befunde aus den Nachstell-Tests des Reviews. |

### Überflüssig

| # | IDs | Test | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|---|
| C13 | RT | `FilterRulesTests.Dot_without_comma_is_a_decimal_point` | streichen, nach Gegenprobe | `Parses_numbers_in_german_and_invariant_notation`, `Elsewhere_a_dot_stays_a_decimal_point` |

### Mutations-Stichprobe

„–“ = kein Test fängt den Bruch. Ein Ort nur mit Zeile meint die Datei darüber. Die Spalte „Lücke“ nennt die Zeile in Teil C.

| Nr. | Bruch | Ort | Inv. | gefangen von | Lücke |
|---|---|---|---|---|---|
| Q1 | Tiebreaker nur mit der ersten PK-Spalte | `QueryBuilder:552` | 1 | `A_chosen_child_is_an_outer_apply_with_its_cond…` | nein |
| Q2 | ROWID-Tiebreaker fällt bei eigener Sortierung weg | `:559` | 1 | `Select_star_without_key_ends_the_order_with_ro…` + 2 | nein |
| Q3 | nicht erzwungener PK gilt als Schlüssel | `:66` | 1 | `A_table_whose_primary_key_is_not_enforced_uses…` + 1 | nein |
| Q4 | View ohne Schlüssel: keine Restspalten hinter der Sortierung | `:561` | 1 | – | C3 |
| Q5 | nicht sortierbare Spalten im Tiebreaker der View | `:563` | 1 | `View_without_key_has_no_rowid_and_orders_by_al…` | nein |
| Q6 | IN-Blöcke ohne Klammern | `:622` | 1 | `In_lists_are_split_into_chunks_of_1000` | nein |
| Q7 | IN-Block um eins zu groß (ORA-01795) | `:58` | 1 | `An_in_list_longer_than_oracle_takes_says_so` + 1 | nein |
| Q8 | NOT-Gruppe: plain NOT schon bei einer bekannten Bedingung | `:513` | 1 | – | C3 |
| Q9 | NeverUnknown ohne Nullable-Prüfung | `:526` | 1 | `A_not_null_column_does_not_make_a_plain_not` | nein |
| Q10 | LIKE ohne ESCAPE | `:679` | 1 | `A_view_writes_values_as_literals_leaves_parame…` + 4 | nein |
| Q11 | „endet mit“ auf CHAR ohne RTRIM | `:594` | 1 | `Text_filters_bind_national_columns_nationally_…` | nein |
| Q12 | ≠ 31.12.9999 ohne NULL-Zeilen | `:657` | 1 | `The_last_day_has_no_day_after_it` | nein |
| Q13 | Textwert immer als VARCHAR2 gebunden | `:697` | 1 | `Text_equality_binds_varchar2_and_char_columns_…` + 1 | nein |
| Q14 | DATE-Spalte mit TIMESTAMP-Bind | `:710` | 1 | `Date_without_time_means_the_whole_day` + 2 | nein |
| Q15 | COUNT ohne AS OF SCN | `:444` | 3 | `Every_statement_of_the_read_path_reads_its_tab…` | nein |
| Q16 | Bedingungstext: Bruchteile der Sekunde weg | `:731` | 3 | – | nein, Integrationstest (gelesen) |
| Q17 | NULL-Marker vertauscht | `:433` | 2 | `Select_lists_rowid_and_projects_each_column_by…` + 1 | nein |
| Q18 | Validate prüft Zeilen einer ausgeschalteten Gruppe | `:88` | 3 | `A_disabled_group_filters_nothing_and_is_not_ch…` + 1 | nein |
| D1 | zwischen: letzter Tag fehlt | `DateRange:95` | 1 | `Date_between_includes_the_last_day` + 2 | nein |
| D2 | > Tag nimmt den Tag selbst mit | `:87` | 1 | `Date_only_comparisons_respect_whole_days` + 3 | nein |
| D3 | zwischen … 31.12.9999 ohne Sonderfall | `:72` | 3 | `Between_up_to_the_last_day_has_no_end` | nein |
| L1 | Backslash im LIKE nicht maskiert | `LikePattern:7` | 1 | `Wildcards_of_the_text_are_escaped` + 1 | nein |
| F1 | überzählige Werte einer Zeile angenommen | `Filtering:324` | 3 | – | C9 |
| F2 | unbekannter Operator aus Datei bleibt aktiv (als =) | `:83` | 3 | `Files_edited_by_hand_are_cleaned_up` + 1 | nein |
| F3 | Gruppen-IDs nicht neu nummeriert | `:196` | 1 | `An_appended_preset_brings_its_groups_with_new_…` + 3 | nein |
| V1 | Punkt immer als Tausendertrenner gelesen | `ValueInput:47` | 3 | `Elsewhere_a_dot_stays_a_decimal_point` | nein |
| V2 | Offset mit 60+ Minuten angenommen | `:156` | 3 | `Invalid_timestamps_with_time_zone_are_explaine…` | nein |
| V3 | Gruppierung in invarianter Schreibweise erlaubt | `:29` | 3 | – | nein, gleichwertig |
| V4 | getipptes 00:00 gilt als ganzer Tag | `:164` | 3 | `Filter_values_parse_back_to_the_original_value` | nein |
| P1 | „1,5“ eingefügt wird Liste 1; 5 | `PastedList:91` | 3 | `Anything_else_is_pasted_as_it_is` | nein |
| P2 | eingefügter Wert mit ; wird zerteilt | `:22` | 3 | `Anything_else_is_pasted_as_it_is` | nein |
| PR1 | Fit: Zeile auf fehlender Spalte bleibt aktiv | `FilterPresets:90` | 3 | `A_tab_differs_from_its_preset_once_rows_or_its…` + 1 | nein |
| PR2 | Fit: doppelte Sortierspalte bleibt | `:95` | 3 | `Sorts_on_columns_that_cannot_be_sorted_are_lef…` | nein |
| W1 | Semikolon in Klammern durchgelassen | `WhereCondition:75` | 5 | `A_condition_that_would_change_the_statement_is…` | nein |
| W2 | -- am Ende schluckt die Klammer | `:25` | 1 | `In_a_statement_the_condition_keeps_to_its_own_…` | nein |
| W3 | eine Klammer zu viel erlaubt | `:89` | 5 | `A_condition_that_would_change_the_statement_is…` | nein |
| O1 | erste Seite ohne neuen Snapshot | `OracleDataAccess:41` | 1 | – | nein, Integrationstest (gelesen) |
| O2 | volle Seite gilt als letzte | `:64` | 3 | – | nein, Integrationstest (gelesen) |
| O3 | 29 Stellen als decimal | `:18` | 2 | – | C7 |
| O4 | Dezimalkomma des Treibers nicht umgesetzt | `:683` | 2 | `Culture_formatted_oracle_decimals_are_normaliz…` | nein |
| O5 | Zeit außerhalb von .NET macht den Block unlesbar | `:600` | 2 | – | nein, Integrationstest (gelesen) |
| O6 | leerer CLOB erscheint als NULL | `:539` | 2 | – | nein, Integrationstest (gelesen) |
| OP1 | negativer Offset positiv gebunden | `OracleParameters:76` | 3 | – | nein, Integrationstest (gelesen) |
| OP2 | DATE-Hinweis wird TIMESTAMP | `:86` | 1 | – | nein, gleiche Zeilen |
| SE1 | Lesesperre im Reader entfernt | `OracleSession:235` | 5 | – | C10 |
| SG1 | FOR UPDATE durchgelassen | `StatementGuard:17` | 5 | `The_nested_reads_of_an_export_refuse_anything_…` + 1 | nein |
| C1 | gekürzter Text ohne „…“ | `CellFormatter:40` | 2 | `Cell_text_is_the_full_value_not_the_display_te…` | nein |
| C2 | CLOB-Vorschau ohne „…“ | `:38` | 2 | `Lobs_raw_and_unsupported_types_get_placeholder…` | nein |
| C3 | Offset nicht angezeigt | `:31` | 2 | `Dates_and_timestamps_use_german_notation_with_…` | nein |
| C4 | TIMESTAMP(7) zeigt sechs Stellen | `:141` | 2 | – | C7 |
| C5 | RAW gekürzt ohne „…“ | `:160` | 2 | – | C7 |
| C6 | einzelnes CR unsichtbar | `:170` | 2 | – | C7 |
| C7 | leeres LOB ohne Kennzeichen | `:37` | 2 | `Lobs_raw_and_unsupported_types_get_placeholder…` | nein |
| B1 | verdrängt den gerade geladenen Block | `RowBlocks:21` | 2 | `The_block_farthest_from_the_newest_goes_first` | nein |
| B2 | Replace setzt die falsche Zeile | `:35` | 2 | `A_row_read_again_replaces_the_held_one_only_wh…` | nein |
| S1 | „Snapshot gewechselt“ bleibt nach neuer Abfrage | `Snapshots:16` | 3 | `A_later_page_from_another_snapshot_is_noticed_…` | nein |
| S2 | Hinweis verschwindet beim nächsten Block | `:17` | 3 | – | C9 |
| RW1 | eine angehängte Zeile übersehen | `RowWatch:63` | 1 | `A_row_beyond_the_held_ones_is_new_only_if_the_…` | nein |
| RW2 | nicht geladene Zeilen zählen als neu | `:92` | 3 | `A_row_beyond_the_held_ones_is_new_only_if_the_…` | nein |
| RW3 | RAW gilt immer als geändert | `:122` | 3 | `Nothing_changed_is_an_empty_round_also_for_raw…` | nein |
| FK1 | Sprungwert mit Punkt | `FkNavigation:144` | 1 | `Decimals_are_written_with_a_comma_a_whole_numb…` | nein |
| FK2 | Sprung aus mehreren Zeilen nimmt nur den ersten Schlüssel | `:240` | 1 | `Values_of_a_jump_fit_on_one_line` + 10 | nein |
| WS1 | angewendete Filter aus Datei nicht repariert | `Workspace:371` | 3 | `Lists_set_to_null_by_hand_are_empty` + 1 | nein |
| O7 | AS-OF-Lesen im neuen Snapshot wiederholt | `OracleDataAccess:27` | 4 | – | C9 |
| AG1 | Agent erfährt nicht, dass Zeilen fehlen | `AgentToolbox.Data:69` | 3 | `Limit_and_size_of_an_answer_hold_and_say_that_…` | nein |
| TK1 | unbekannte Richtung im Link wird still zu aufsteigend | `TableLink:339` | 3 | `Foreign_input_is_refused_with_the_reason` | nein |
| R4 | Validate prüft Zahlen nicht spaltengerecht („1.234.567“ abgelehnt) | `Filtering:359` | 3 | – | C7 |
| O8 | ToNumber rundet die Nachkommastellen weg | `OracleDataAccess:695` | 2 | – | nein, Integrationstest (gelesen) |
| PL1 | End meldet immer „zählt“ | `PageLoads:92` | 4 | `A_new_query_supersedes_the_block_still_loading` + 2 | nein |
| PL3 | verdrängtes Laden wird nicht abgebrochen | `:76` | 4 | `Closing_the_grid_cancels_the_block_still_loadi…` + 4 | nein |
| PL4 | Abbruch nicht als solcher gemerkt | `:59` | 4 | `Cancel_stops_the_running_load_and_its_result_s…` | nein |
| TT1 | ReadFilter ohne Bedingungen des Links | `TableTab:412` | 1 | `A_linked_tab_opens_beside_its_source_with_the_…` + 7 | nein |
| TT2 | Sortierklick beendet das Warten nicht | `:202` | 1 | `Deferred_rows_wait_until_the_grid_asks_in_anot…` | nein |
| TT3 | Fit nur in der Leiste, nicht im gelesenen Filter | `:927` | 3 | `A_links_filters_and_sorts_are_fitted_to_the_ta…` | nein |
| TT4 | SQL-Bedingung nicht wiederhergestellt | `:1079` | 3 | `The_condition_is_saved_and_a_time_travel_tab_h…` | nein |
| TT5 | neue Struktur verwirft ausstehende Änderungen | `:913` | 5 | `A_tab_with_changes_keeps_their_structure_one_w…` | nein |
| TT6 | Link bewegt sich, Zeilen gelten nicht als veraltet | `:521` | 1 | `It_follows_the_focused_row_and_marks_its_rows_…` + 2 | nein |
| TT7 | SQL-Anzeige aus ungültigen Zeilen | `:475` | 3 | – | C9 |
| TT8 | Verknüpfung lösen verliert die Bedingungen | `:555` | 1 | `A_link_along_the_csharp_model_waits_for_the_mo…` + 4 | nein |
| TT9 | fehlende Obergrenze wird durch die untere ersetzt | `:38` | 3 | – | C9 |
| TL1 | Link liest ausstehende Änderungen weg | `TabLink:51` | 5 | `It_holds_for_a_new_row_a_typed_key_and_its_own…` | nein |
| TL2 | folgt einem nicht geschriebenen Schlüssel | `:90` | 1 | `It_holds_for_a_new_row_a_typed_key_and_its_own…` | nein |
| DP1 | Detail lädt bei Schreiben in fremdem Workspace neu | `DetailPane:97` | 5 | `A_reload_of_the_host_or_of_the_same_table_reac…` | nein |
| WR1 | Runde einer alten Abfrage zählt | `WatchRunner:230` | 4 | `A_round_read_before_a_new_query_is_dropped` | nein |
| WR2 | Runde ab Zeile > 0 im alten Snapshot | `:229` | 3 | `A_round_starts_a_new_snapshot_unless_it_reads_…` | nein |
| WR3 | Runde während des Ladens | `:140` | 4 | `Rounds_pause_while_the_tab_is_hidden_and_the_w…` | nein |
| WR4 | Ende der gehaltenen Zeilen falsch gerechnet | `:237` | 1 | – | C6 |
| WR5 | Runde liest eine Zeile zu wenig | `:226` | 1 | `Changed_values_are_redrawn_in_place_with_the_p…` | nein |
| CF1 | Wert mit Randleerzeichen angeboten | `CellFilters:253` | 3 | `Marked_values_are_refused_if_one_is_pending_ca…` + 1 | nein |
| CF2 | NULL der Markierung fällt weg | `:194` | 1 | `Marked_cells_are_read_with_the_rows_not_loaded…` + 2 | nein |
| CF3 | TIMESTAMP(9) als Gleichheitsfilter | `:247` | 1 | `Filtering_by_a_value_takes_its_exact_text_or_o…` | nein |
| CF4 | Zellfilter in Zeitreise angeboten | `:54` | 3 | – | C9 |
| CF5 | ausstehende Werte in „In den markierten Werten“ | `:229` | 3 | `Marked_cells_are_read_with_the_rows_not_loaded…` | nein |
| TD1 | beobachteter Tab liest auf der Workspace-Session | `TabData:22` | 5 | `A_watched_tab_reads_on_the_watch_session_until…` | nein |
| TD2 | Zeitreise liest den Stand von jetzt | `:21` | 5 | `Time_travel_opens_a_tab_of_the_chosen_time_tha…` | nein |
| GR1 | nicht lesbarer Wert editierbar | `GridRows:46` | 2 | `Numbers_beyond_decimal_cannot_be_edited_in_the…` | nein |
| GR2 | unbekannter Enum-Wert nicht markiert | `:139` | 2 | – | C9 |
| SH1 | Sprung aus Zeitreise zeigt jetzt | `ShellState.Tabs:367` | 3 | `A_jump_from_a_time_travel_tab_stays_at_its_poi…` | nein |
| SH2 | „Als Tab öffnen“ verliert die eigenen Filter | `:299` | 3 | `Open_as_tab_makes_a_linked_tab_with_the_rows_a…` | nein |
| PL2 | Sortierklick verdrängt den schon neuen Block | `PageLoads:74` | 4 | `A_sort_click_supersedes_only_a_load_of_another…` | nein |
| RF1 | fremdes Grid des Tabs bewegt den verknüpften Tab | `RowFocus:36` | 1 | `Only_the_grid_that_reported_last_moves_it_when…` | nein |
| FS1 | SQL-Anzeige der Zeitreise ohne AS OF | `FilterStatement:23` | 3 | – | C9 |
| SH3 | Zeitreise verliert die Sortierung | `ShellState.Tabs:709` | 1 | `Time_travel_opens_a_tab_of_the_chosen_time_tha…` | nein |
| LT1 | Zeitpunkt einer anderen Datenbank bleibt offen | `WorkspaceLifecycle.TimeTravel:145` | 3 | `A_time_travel_tab_from_the_file_of_another_dat…` | nein |
| FD1 | jede Bewegung liest nach 300 ms statt nur die letzte | `FollowDelay:19` | 4 | hängt | nein |
| FG0 | SONDE: GetRowsCoreAsync wirft immer | `FerretGrid:996` | 1 | – | C1 |
| FG1 | verspäteter Block wird übernommen | `:1039` | 4 | – | C1 |
| FG2 | alte Blöcke bleiben nach neuer Abfrage | `:1014` | 1 | – | C1 |
| FG3 | alte Zählung bleibt nach Filterwechsel/F5 | `:484` | 3 | – | C1 |
| FG4 | Ende der Tabelle nicht gemeldet | `:1073` | 1 | – | C1 |
| FG5 | Grid liest ohne SQL-Bedingung und ohne Link | `:1021` | 1 | – | C1 |
| FG6 | Abbruch ohne Meldung | `:1049` | 4 | – | C1 |
| FG7 | neu geladener Block zeigt ausstehende Änderungen nicht | `:634` | 5 | – | C1 |
| FG8 | geschriebene Zeilen übernehmen den DB-Wert nicht | `:1058` | 2 | – | C1 |
| FG9 | Nachlesen einer Markierung in anderer Ordnung | `:1154` | 1 | – | C1 |
| FG10 | Beobachten liest im alten Snapshot | `:1311` | 3 | – | C6 |
| FG11 | Sortierrichtung vertauscht | `:997` | 1 | – | C1 |
| GB1 | Block vor der ersten Zeile geht an Oracle | `GridBase:139` | 1 | – | C1 |
| GB2 | Sortierklick lässt alten Block laufen | `:131` | 4 | – | C1 |
| TV1 | ungültige Filterzeile wird angewendet | `TabView:631` | 3 | – | C2 |
| TV2 | laufende Zählung überlebt neue Abfrage | `:790` | 4 | – | C2 |
| TV3 | abgelehnte SQL-Bedingung lädt trotzdem neu | `:703` | 3 | – | C2 |
| TV4 | zurück zur Filterleiste ohne neu zu laden | `:739` | 3 | – | C2 |
| TV5 | verknüpfter Tab liest nach Bewegung nicht | `:1125` | 1 | – | C2 |
| TV6 | Reload nach Schreiben/Rollback tut nichts | `:971` | 3 | – | C2 |
| TV7 | Sortierung der Vorlage ignoriert | `:638` | 1 | – | C2 |
| TF1 | verspätete Zählung zählt | `TabFooter:170` | 4 | `A_cancelled_count_lets_go_of_the_footer_at_onc…` | nein |
| TF2 | Reset bricht Zählung nicht ab | `:141` | 4 | – | C2 |
| TF3 | Zählung ohne SQL-Bedingung/Link | `:163` | 3 | – | C4 |
| TF4 | Hinweis auf ersetzten Snapshot fehlt | `:57` | 1 | – | C4 |
| DV1 | Detailbereich außer Sicht wird nicht als veraltet gemerkt | `DetailPaneView:271` | 3 | `` | nein |
| DV2 | alter Fehler bleibt beim nächsten Lesen | `:390` | 4 | – | C9 |
| DV3 | Detailbereich wendet ungültige Zeile an | `:438` | 3 | `Filter_unfolds_the_pane_s_own_bar_and_applies_…` | nein |
| FB1 | Vorlage umgeht Fit und Anhängen | `FilterBar:358` | 3 | – | C5 |
| FB2 | entfernte Zeile filtert weiter | `:377` | 3 | – | C5 |
| CB1 | letzte Tastenanschläge der Bedingung fehlen | `ConditionBar:89` | 3 | – | C5 |
| JS1 | fehlgeschlagener Block gilt als leere Tabelle | `grid.js:1495` | 4 | – | C8 |
| JS2 | NULL unsichtbar | `:584` | 2 | – | C8 |
| JS3 | F5/Filter leert die Blöcke nicht | `:1618` | 1 | – | C8 |
| JS4 | Platz der Sortierspalte falsch | `gridSort.js:18` | 3 | `The_javascript_modules_pass_their_tests` | nein |
| TV8 | SONDE: FilterByCellAsync wirft immer | `TabView:653` | 3 | – | C2 |
| TV9 | SONDE: ApplyFiltersAsync wirft immer (Filterzeilen) | `:631` | 3 | – | C2 |
| DV4 | Detailbereich liest nach Bewegung nicht | `DetailPaneView:391` | 1 | – | C9 |

## Teil D – Doku und Regeln

| # | Vorschlag |
|---|---|
| D1 | `.claude/rules/ui-grid.md`: „`applyColumnState` mit unveränderter Sortierung liest trotzdem neu“ stimmt für AG Grid 36.2 nicht (nachgestellt: keine Abfrage). |
| D2 | `ui-grid.md`: neu aufnehmen, was `refreshInfiniteCache` und `purgeInfiniteCache` behalten (Zeilenzahl, „Ende bekannt“) und dass ein gescheiterter Block nie von selbst wiederkommt. |
| D3 | `docs/architecture.md` 1.4 und der Kommentar an `NeverUnknown`: Oracle 23 meldet die Spalte einer View über einen Outer Join und eine mit `ENABLE NOVALIDATE` als nullbar (gemessen); die Vorsicht darf bleiben, die Begründung nicht als Tatsache. |
| D4 | `QueryBuilder.cs:561`: „fully deterministic unless rows are exact duplicates“ stimmt nicht, LOB und Offset zählen nicht mit (A16). |

## Nicht bestätigt

- **RD11** (`≠` verliert NULL-Zeilen, wenn das Dictionary NOT NULL sagt): gemessen gegen Oracle 23 mit einer View über einen Outer Join und mit `ENABLE NOVALIDATE`; beide Spalten kommen als nullbar, die Zeilen bleiben.
- **RD5b** (View mit deklariertem, aber doppeltem Schlüssel verliert beim Blättern Zeilen): bei 20.000 Zeilen mit demselben Schlüsselwert nicht nachstellbar; steht bei A16 als offene Lücke.
- **RG6**, Teil „der Serverprozess stirbt“: Die Session antwortet nach ORA-16951 weiter (A17).
- **RD-V2** (`N'…'` in der SQL-Bedingung bei einer Datenbank ohne Unicode): nicht geprüft, der Container hat AL32UTF8.

## Fragen an den Nutzer

1. **Umfang:** alles in einem Paket R16 (Teil A bis D), oder A als Patch und B bis D danach? Vorschlag: ein Paket, B1 zuerst, weil es sechs Befunde trägt.
2. **A15, Leerraum:** sichtbar machen (Leerzeichen am Rand als gedämpftes `·`, Tab und Steuerzeichen als Zeichen, mehrere Leerzeichen erhalten)? Es ändert das Aussehen des Grids. Vorschlag: ja, CHAR ohne die Auffüllung.
3. **A11, lange Zahlen im Filter:** genau binden (bis 38 Stellen) statt nur ablehnen? Vorschlag: binden; dann entfällt auch die Meldung aus 3.83.0 A21.
4. **A27, Prod-Log:** Kommentare und gequotete Namen, die keine Spalte des Statements sind, ebenfalls maskieren? Die Regel in `CLAUDE.md` nennt bisher nur Bind-Werte und Text-Literale. Vorschlag: ja.
5. **A16, Views:** Die längere Sortierung kostet bei großen Views Zeit und Temp-Platz. Vorschlag: immer anhängen, wenn die View LOB- oder TSTZ-Spalten hat, und vorher messen.

## Entscheidungen des Nutzers (2026-12-23)

„Vorschläge übernehmen“, also:
1. Alles in **einem** Paket R16 (Teil A bis D), B1 zuerst.
2. A15: Leerraum sichtbar machen – mehrere Leerzeichen erhalten, Tab und Steuerzeichen als Zeichen, Leerzeichen am Rand als gedämpftes `·`; CHAR ohne die Auffüllung.
3. A11: lange Zahlen im Filter genau binden, in der Zelle ablehnen.
4. A27: Kommentare und gequotete Namen, die keine Spalte des Statements sind, im Prod-Log maskieren.
5. A16: bei Views mit LOB- oder TSTZ-Spalten die Sortierung ergänzen, vorher messen.

## Anhang – Landkarte (Snapshot 4db8e62e)

### Kern: Typen und Zustände
- `FilterRow`/`FilterRowGroup` (TableTab.cs): Zeile der Filterleiste, wie getippt, mit `Error`. → `ToCondition()` → `FilterCondition`.
- `TableTab`: `FilterRows` (bearbeitet) → `AppliedFilters` (angewendet) → `ShownFilters` (+ Bedingungen von `Link`) → `ReadFilter` (`RowFilter`: Zeilen **oder** SQL-Bedingung). Dazu `Sorts`, `RowsLoaded`, `AllRowsLoaded`, `TotalCount`, `LastQueryTime`, `DataAsOf`, `SnapshotMoved`, `Error`/`Failure`, `RowsDeferred`, `RowsStale`, `TimeTravel`, `Watch`.
- `SqlConditionState`: Text (bearbeitet) → Applied → Origin.
- `FilterRules`/`QueryBuilder.Validate`: prüft je Zeile; `ValueInput`, `DateRange`, `FilterSemantics`, `FilterGroups` deuten die Werte.
- `QueryBuilder.Builder`: WHERE, ORDER BY mit Tiebreaker (PK → ROWID → alle Spalten), Projektionen, Binds → `SelectQuery`.
- `OracleDataAccess`: `ReadPageAsync` (Offset 0 = neuer Snapshot in gesperrter Session), `CountAsync`, `ReadRow`/`ReadValue` → `RowData` (`RowKey` + Werte) → `RowPage`.
- `TabData.GetAsync`: Session des Tabs – Zeitreise `active.Reads.AsOf`, beobachtet `active.WatchReads`, sonst Workspace.
- `GridBridge`/`PageLoads`/`PageLoad`: ein Laden zur Zeit; laufend → gezeigt → abgebrochen | verdrängt (`End` false) | fertig.
- `RowBlocks`: Rohzeilen der gehaltenen Blöcke (40 × 500). `GridRows`: Zeile + `ChangeTracker` → Zellen für grid.js. `CellFormatter`: Wert → Text.
- `TabLink`/`DetailPane`/`RowFocus`/`FollowDelay`: folgt der fokussierten Zeile der Quelle; `Hold` hält an.
- `TabWatch`/`WatchRunner`/`RowWatch`: Runden über die sichtbaren Zeilen, Vergleich nach Schlüssel.

### Eintrittspunkte
Gemeinsames Ende **(R)**: `TabView.RefreshAsync` → `FerretGrid.RefreshAsync` (`TotalCount` = null) → `GridBridge.RefreshAsync`/`SetSortsAsync` (`Loads.Supersede`) → grid.js `refresh`/`setSorts` → AG Grid leert → `datasource.getRows` → `GridBase.GetRows` → `FerretGrid.GetRowsCoreAsync` → `Loads.Start` → `ShellState.RunDbAsync` → `TabData.GetAsync` → `ReadPageAsync` → `QueryBuilder.BuildSelect` → `OracleSession.ExecuteReaderAsync` (`GuardReadOnly`) → `ReadRow` → `Loads.End` → `Changes.Adopt`, `Blocks.Keep`, `GridRows.Build` → grid.js `successCallback` → `renderCell`; Fußzeile über `OnPageLoaded`.

1. **Filterleiste anwenden** (Enter, Knopf, Ctrl+Enter über `ShellActions`/`TabCommand.ApplyFilters`): `TabView.ApplyFiltersAsync` → `TableTab.ValidFilters` → `AppliedFilters` → (R).
2. **Zeile entfernen, leeren, Gruppe auflösen** (`FilterBar.RemoveRow`/`ClearAsync`/`DissolveAsync`) → `OnApply` → 1.
3. **Vorlage** (`PresetMenu` → `FilterBar.ApplyPresetAsync` → `FilterPresets.Apply`/`Fit` → `SetFilterRows`) → `ApplyFiltersAsync(sorts)` → (R) über `setSorts`.
4. **Liste einfügen** (dom.js `listPaste` → `FilterBar.ListFromPaste` → `PastedList.ToFilterValue`), `ValuePicker` (Enum-Werte) → 1.
5. **Zellmenü und Inspektor**: `CellFilterMenuItems`/`FerretGrid.FilterRowsOfAsync` → `CellFilters.Of`/`InList`/`MarkedAsync` → `TabView.FilterByCellAsync` → `AddCellFilter` → 1; `ColumnInspector` (Zeile 475).
6. **SQL-Bedingung**: `StartCondition` (`QueryBuilder.ConditionText`) → `ConditionBar` → `ApplyConditionAsync` → `TableTab.ApplyCondition` (`WhereCondition.Problem`) → (R); zurück `BackToFilterBarAsync`/`EndConditionAsync`; `RecordConditionAsync`.
7. **FK-Sprung**: `FkJumpSection`/`RowFormPanel`/`ResultFormPanel` → `FkNavigation.Outgoing`/`Incoming` → `ShellState.OpenFiltered` → `FilteredTab` (erbt `TimeTravel`) → neuer Tab liest wie 21.
8. **Verknüpfter Tab**: `ShellState.OpenLinked`/`OpenLinkedWhereSet`/`OpenDetailAsTab` → `LinkTo`; `RowFocus.Moved` → `FollowLink` → `TabLink.Follow` → `RowsStale`, `LinkChanged` → `TabView.OnLinkChanged` (`FollowDelay`) → `ReadIfStaleAsync` → (R); `Unlink`/`KeepFilters`.
9. **Detailbereich**: `DetailPane.Show`, `DetailPaneView` (`ReadAsync`, `ApplyFiltersAsync`, `FilterByCellAsync`, `OnTabCommand` → `ReloadsOn`) – eigenes `FerretGrid` mit `IsDetail`.
10. **Sortieren**: Klick auf den Kopf (AG Grid → `GetRows` mit neuer Ordnung, dazu `OnSortChanged` → `Supersede(keep)`), Spaltenmenü (`SortAction`, `GridBase.SortAsync` → `setSorts`).
11. **Weitere Blöcke beim Scrollen** (AG Grid → `GetRows` mit `startRow` > 0; `Snapshots.Next`); verdrängte Blöcke werden neu gelesen; `restoreRow` nach dem Wiederherstellen.
12. **F5, Knopf, „Laden“** (`TabCommand.Refresh`, `OnLoad`; `RowsDeferred`/`StillDeferred`) → (R).
13. **Neu laden nach Schreiben, Commit, Rollback, Undo, Sessionverlust, Import offener Änderungen**: `TabCommand.Reload` (`WorkspaceEditing` 625, 828, 912, 937, `.Undo` 47, `ReloadTableTabs`, `ChangesPanel` 233, `.PendingImport` 80) → `FerretGrid.ReloadAsync` → `refreshInfiniteCache` (Blöcke an Ort und Stelle, kein Zurücksetzen von `TotalCount`).
14. **Zählen**: `TabFooter.CountAsync` → `CountAsync` → `TotalCount` → grid.js `setRowCount`; `Reset`, `CancelCount`.
15. **Abbrechen**: `RunProgress` → `PageLoads.Cancel`; „Session trennen“ (`ResetSessionAsync`, `TabData.ResetOf`); Tab schließen → `GridBridge.DisposeAsync`.
16. **Link** `ferretsharp://` (`Core/Links/TableLink.Parse`) → `ShellState.OpenPendingLink` → `FitToStructure` → `TableTab.UseStructure` (`FilterPresets.Fit`) → 21.
17. **Agent**: `WorkspaceLifecycle.Agent` (Zeile 80–95, Tab öffnen, `FitToStructure`); `AgentToolbox.Data` (Zeile 60–100, 340–360: Filter → `ReadPageAsync`/`CountAsync` auf der Agenten-Session). Was ein Agent lesen darf, ist nicht Teil des Ablaufs.
18. **Wiederherstellen, wieder öffnen, duplizieren**: `Workspace.Normalized` (`FilterCondition.FromFile`, `SortSpec.FromFile`, `SqlConditionState.Normalized`) → `ShellState.RestoreTab` → `TableTab.Restore`, `RestoreLink`, `ConfirmLinks`; `ReopenClosedTab`; `DuplicateTab`.
19. **Zeitreise**: `WorkspaceLifecycle.TimeTravelAsync`/`OpenAtStart` → `ShellState.OpenTimeTravel`; `CheckTimeTravelAsync` beim Wiederherstellen; liest `AS OF SCN` über `active.Reads`.
20. **Beobachten**: `TabFooter.StartWatchAsync`/`TabBar` → `WorkspaceLifecycle.StartWatch` → `FerretGrid.FollowWatch` (`ReloadAsync`) → `WatchRunner.RunAsync`/`RoundAsync` → `IWatchedGrid.ReadAsync` → `RowWatch.Compare` → `updateRows` oder `ReloadAsync`; Ende von Hand, nach Zeit, bei Fehler.
21. **Tabelle öffnen** (Explorer, Schnellsuche, Tabellen-Link, Code): `ShellState.OpenTable` → `TabView.OnInitializedAsync` (Struktur, `UseStructure`) → `FerretGrid.OnAfterRenderAsync` → `CreateAsync` → erster Block.
22. **Struktur, Darstellung, Schema neu**: `OnPresentationChanged`, `OnShellChanged`, `UpdateColumnsAsync` → `ReloadAsync`; `StructureVersion`, `DropStaleStructure`; `ShowInvisibleAsync`.
23. **Session weg, neu verbunden, gesperrt/freigeschaltet**: `OnWorkspacesChanged`, `ClearWorkspaces`, Wiederherstellen über 18 (nur, was das für die gezeigten Zeilen heißt).
24. **Nachlesen einer Markierung**: `FerretGrid.ReadRowsAsync` (Füllen, Kopieren, „In den markierten Werten“) mit `ReadFilter`/`Sorts` von jetzt und dem Anker in `CellCopies.RowsAsync`.
25. **Ausstehende Änderungen über den Zeilen**: `FerretGrid.GridRow`/`Shown`, `GridRows.Build`, `ChangeTracker.Adopt`/`Find`, `SetNewRowsAsync`.
26. **Tab in eigenem Fenster**: `SatelliteActions` (Anwenden, F5, SQL-Bedingung); `Shell.Shows(tab)`.
27. **Der Filter als Text**: `TableTab.EditedFilter`, `FilterStatement`, `TabView.ShowSql`/`ShowPlan`/`OpenInSqlEditor`, `BuildSelectStar`, `FilterSummary`, `ActiveFilterCount` – müssen dasselbe sagen wie das, was gelesen wird.

### Dateien, vollständig zu lesen (rund 7.000 Zeilen)
Core/Query: `QueryBuilder.AsOf.cs` 60, `Filtering.cs` 374, `ValueInput.cs` 182, `DateRange.cs` 113, `LikePattern.cs` 13, `BindValues.cs` 48, `FkNavigation.cs` 266, `FkLink.cs` 61, `PastedList.cs` 256, `RowFilter.cs` 81, `FilterPresets.cs` 135, `SqlEditor/WhereCondition.cs` 130.
Core/Oracle: `OracleReading.cs` 82, `CountingReader.cs` 199, `OracleParameters.cs` 96, `StatementGuard.cs` 102. Core/Schema: `ColumnCategory.cs` 56. Core/Connections: `ReadSessionData.cs` 96.
Core/Data: `CellFormatter.cs` 173, `RowBlocks.cs` 90, `RowWatch.cs` 137, `Snapshots.cs` 18.
UI/State/Grid: `GridBridge.cs` 326, `GridRows.cs` 208, `PageLoads.cs` 139, `CellFilters.cs` 262, `WatchRunner.cs` 256, `TableGridColumns.cs` 117, `FilterStatement.cs` 26.
UI/State/Tabs: `TabWatch.cs` 83, `TabData.cs` 41, `DetailPane.cs` 153, `TabLink.cs` 141, `FollowDelay.cs` 44, `RowFocus.cs` 83.
UI/State/Workspaces: `WorkspaceLifecycle.Watch.cs` 41, `WorkspaceLifecycle.TimeTravel.cs` 265 (ohne `RestoreAsync`).
UI/Components/Grid: `GridBase.cs` 164, `TabFooter.razor` 237, `DetailPaneView.razor` 487. UI/Components/Filter: `FilterBar.razor` 474, `ConditionBar.razor` 165, `ValuePicker.razor` 215, `PresetMenu.razor` 307. UI/wwwroot/js: `gridSort.js` 25.

### Geteilte Dateien, nur die genannten Teile vollständig (rund 3.500 Zeilen)
- `Core/Query/QueryBuilder.cs`: bis 245 (ohne `BuildColumnValues`), 395–742. Nicht: LOB, Lookup, `BuildRowsByKeys`, Audit.
- `Core/Oracle/OracleDataAccess.cs`: 1–75, 300–345, 505–719.
- `Core/Data/DataModel.cs`: `RowKey`, `BigNumber`, `PreciseTimestamp`, `LobValue`, `OutOfRangeTime`, `RowPage`, `IDataAccess`.
- `Core/Oracle/OracleTypeMapper.cs`: `IsEditableValue`, `ValuesEqual`, `IsLocalTimeZone`; `Core/Schema/OracleTypes.cs`: `BindTypeOf`, `TextBindTypeOf`, `HoldsWholeNumbers`, die `Is…`-Fragen.
- `Core/Oracle/OracleSession.cs`: `ExecuteReaderAsync`, `GuardReadOnly`, die Wiederholung im neuen Snapshot; `.Transactions.cs`: `RefreshSnapshotAsync`, `RestartSnapshotCoreAsync`.
- `Core/Workspaces/Workspace.cs`: `TabState`, `TabLinkState`, `DetailPaneState`, `TimeTravelState`, `SqlConditionState`, `Normalized`. `Core/Links/TableLink.cs`: Lesen und Schreiben von Filtern und Sortierung.
- `UI/State/Tabs/TableTab.cs`: 1–70, 95–210, 225–730, 885–930, 985–1082.
- `UI/Components/Grid/TabView.razor`: Markup bis 280, 456–530, 610–810, 860–970, 1054–1129.
- `UI/Components/Grid/FerretGrid.razor`: 100–260, 395–600, 634–645, 710–725, 938–955, 990–1085, 1120–1165, 1236–1361.
- `UI/wwwroot/js/grid.js`: 72–200 (Kopf), 573–720, 855–900 (`selectArrived`), 1375–1620, 1625–1700. `dom.js`: `listPaste`.
- `UI/State/Shell/ShellState.Tabs.cs`: 180–400, 695–715, 1030–1055, 1246–1350, 1438–1470, 1578–1665; `ShellState.Pending.cs` 95–130; `WorkspaceLifecycle.Agent.cs` 60–110; `UI/State/Tabs/SatelliteActions.cs`; `ShellState.RunDbAsync`.

### Von den Agenten ergänzt
- Neuladen nach einem Statement von SQL-Editor oder LINQ-Konsole und nach DDL (`StatementRunner.FinishAsync`), nach dem Freischalten (`WorkspaceLifecycle.UnlockAsync`), weitere in `WorkspaceEditing.Undo.cs`: gehört zu 13, für A1 der häufigste Weg.
- Füllen, Entf, Ctrl+D und Einfügen lesen nach (`GridEditing.FillAsync`): eigener Leser hinter 24.
- „Wert setzen …“, LOB-Dialog und Zellmenü halten Zeilen über ein Neulesen hinweg (A3); `TimePointDialog` wartet vor 19 (A26).
- Audit-Hervorhebung je Block (`GridAuditChanges`, A14).
- `restoreScroll` hinter das Ende, Scrollbalken nach neuem Filter (A2); ▲ ▼ im Formular fordern Blöcke an (`FocusRowAsync`); Anzeigespalten laden neu (`OnDisplayColumnsChanged`, zu 22).

### Nicht gelesen
Von keinem Agenten vollständig: `CountingReader`, `TableGridColumns`, `PresetMenu.razor`, `SatelliteActions`, Teile von `ShellState.Tabs.cs` und `dom.js` außer `listPaste`.
