# R24 Fehler, Tests und Doku nach dem zweiten Tiefen-Review des Schreibwegs → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-write-path.md`) in **einem** Paket. Auftrag des Nutzers (2026-12-25): „Review Schreibweg – Auto-Lauf von deep-review: prüfen, beheben, offener PR, kein Merge“. Branch `wp/r24-review-write-path`, Basis `1df5e122`. Was der Nutzer danach bestätigt hat, steht im Review unter „Entscheidungen des Nutzers“; die übrigen technischen Festlegungen unten sind Vorschläge.

## Welche Zeile gemeint ist (A1, A2, A4, A6, A7, A8, A29)
- **Position:** `RowBlocks.Moves` zählt, wie oft die Zeilen verrutscht sind; `GridPage.Moves` trägt den Stand zu `grid.js`, jeder ändernde Aufruf schickt ihn zurück, `FerretGrid.RowsMoved` lehnt einen anderen ab. `dropEditor` in `grid.js` schließt einen offenen Editor, dessen Zeile verrutscht ist, und meldet es über `OnEditMoved`.
- **Schlüssel:** `RowIndex` merkt sich jeden Umzug mit seinem Zeitpunkt. Was ein Schreibvorgang bewegt, geschieht gleichzeitig, sonst liefen zwei getauschte Schlüssel ineinander. `ChangeTracker.KeySince(key, moment)` ist die Frage dazu, `ChangeTracker.Now` der Zeitpunkt.
- **Zeilen, die es nicht gibt:** `RowChange.IsUnwanted` (INSERT zurückgenommen, zum Löschen markiert). Änderungen an einer nicht mehr geführten Zeile lehnt der Tracker ab.
- **Neulesen:** `RowChange.SeeAgain` nimmt die übrigen Spalten einer bearbeiteten Zeile auf; `ExpectedOf` vergleicht mit dem Wert, auf dem bearbeitet wurde.
- **Reihenfolge:** `UndoFlush` stellt neue Zeilen vorn wieder ein, `WorkspaceEditing.Ordered` kennt die Selbstreferenzen auf jedem Weg.

## Was der Editor zurückgibt (A3, A5, A27, A28)
- `LineBreaks.In`/`Keep` in `Core/Data`; das Grid erfährt je Zelle über `__ml`, dass ein mehrzeiliges Feld nötig ist.
- `OracleTypes.LengthOf` zählt wie Oracle. Gemessen (Oracle 23, AL32UTF8, nationaler Zeichensatz AL16UTF16): ein Emoji zählt in `VARCHAR2(n CHAR)` und `CHAR(n CHAR)` einmal, in `NVARCHAR2` und `NCHAR` zweimal; `CHAR` füllt entsprechend auf.

## Wie lange etwas gilt (A9–A12, A15, A21–A23)
- **Lauf:** `WorkspaceEditing.EditorAsync(run)` ist der einzige Weg zum Editor, nach jedem Warten zählt `run.Stale`.
- **Entscheidung:** `ContinueAsync` räumt auf, wenn der Versuch anders endet als mit einer weiteren Frage. `ResolveAsync` tut es dort, wo nichts weitergeht (Abbrechen, „Verwerfen“ in einem Redo).
- **Bestätigung:** `RollbackShown` neben `CommitShown`; vor DDL `StatementRunner.WrittenSince` gegen das Gezeigte.
- **Ende ohne Commit:** `EndedWithoutCommit` macht ausstehend, vergisst den Verlauf und liest alle Tabellen-Tabs neu (A13).
- `DatabaseException.WasSent` unterscheidet ein verlorenes COMMIT von einem nie gesendeten.

## Verknüpfter Tab (A16)
- `TableTab.HoldLink` lässt den Tab bei den Zeilen, die er zeigt, wenn eine Zelle offen ist oder ihr Wert ausstehend wurde.
- `FollowWhenShown` läuft bei jedem Zeichnen der Shell. Es wartet jetzt, solange die Verzögerung nach dem Fokus läuft (`FollowDelay.IsWaiting`), und solange eine Zelle ihren Wert nicht hergibt.

## Tests
- Die Fakes enden und verweigern wie die Session: Ein gescheiterter Rollback hat die Transaktion schon aufgegeben, ein gescheitertes Schreiben hat eine begonnen, ein COMMIT ohne Transaktion wird abgelehnt.
- Jeder Fix einmal zurückgenommen, jede Lücke der Stichprobe noch einmal gebrochen; Tabelle im Review, Teil C.

## E2E
Eigene Testinstanz gegen einen eigenen Container, mit einem Verzögerungs-Proxy davor. A1 bis A5, A7, A12 und A16 im Fenster geprüft; A2 beim Neulesen nach einem Schreiben, während in einer anderen Session eine Zeile davor eingefügt wurde. Ein Doppelklick in eine Zelle mit echter Maus, der Rest über CDP. Gefunden: Der Rollback-Dialog nannte Ausstehendes „wird vor dem Commit geschrieben“; er hat jetzt einen eigenen Text.
- Nachgeholt am 2026-12-25 mit echten Mausklicks: der Doppelklick auf „Überschreiben“ (A11, die zweite Frage lag genau unter dem Mauszeiger und blieb stehen), die Frage vor DDL, während ein Tab in eigenem Fenster schreibt (A15), und ein Doppelklick in eine Zelle, während der Workspace über eine verzögerte Verbindung gesperrt wird (A17).
- Nicht im Fenster geprüft: die beiden Korrekturen aus dem dritten Durchgang des Code-Reviews.

## Nachtrag: Code-Review (2026-12-25)
Auto-Lauf, ein unabhängiger Prüfer über den ganzen Branch, danach über die Korrekturen.

**Erster Durchgang** (`1df5e122..a9ef2e17`): kein S, zwei M, sechs K; alle bestätigt und behoben.
1. **M, Rückschritt durch A7:** Nach F5 vergaß Ctrl+Z oder Ctrl+Y, auf welchem Wert eine Eingabe entstanden war; das Schreiben überschrieb den Wert eines Kollegen ungefragt. `RowState.EditedOn` hält ihn jetzt mit.
2. **M:** „Überschreiben“ überlebte ein Redo, das mit „Verwerfen“ endete.
3. **K:** Ob Zeilen verrutscht sind und welche der LOB-Editor meint, richtete sich nach dem letzten bekannten Umzug bzw. dem Öffnen. Jetzt gilt, seit wann das Grid die Zeile zeigt (`RowBlocks.CameAt`).
4. **K:** Eine nicht gewollte neue Zeile hielt den Tab nach einem Ende ohne Commit als „geändert“ fest.
5. **K:** Drei Ränder des verknüpften Tabs, darunter ein eigener Hinweis für eine offene Zelle.
6. **K:** Die Umzüge der Schlüssel wuchsen ohne Grenze; höchstens 10.000, ältere gelten als „nicht mehr da“.
7. **K:** Das Kontextmenü nannte seine Zeile ohne den Stand der Zeilen.
8. **K:** Platzhalter im Review-Dokument.

**Vorher schon da, mit behoben (M):** der Editor über einer Zelle, die mit einem anderen Wert zurückkommt (`dropChangedEditor`). Seit A14 wird öfter neu gelesen, der Fall wurde also wahrscheinlicher.

**Vorher schon da, im Backlog:** Der LOB-Editor ersetzt beim erneuten Öffnen die Konflikt-Referenz (behoben: `fix-write-path-leftovers.md`); ein zweites „Rollback“ nach einem gescheiterten liest Tabs ohne eigene Änderungen nicht neu.

**Zweiter Durchgang** (`a9ef2e17..b06c3f53`): kein S, kein M aus den Korrekturen, fünf K, alle behoben:
- **N1:** `MovedFrom` lief je Zeile durch alle Umzüge, gemessen 2,6 s nach 10.000 Löschungen. `ChangeTracker.KeysSince` baut die Umzüge einmal je Block auf.
- **N2:** Der LOB-Dialog las noch unter dem alten Schlüssel, nur das Speichern folgte dem neuen.
- **N3:** Ob die Zelle einen anderen Wert hat, verglich `grid.js` nur am gekürzten Anzeigetext. Der Editor schickt jetzt den Text mit, mit dem er begann, .NET vergleicht.
- **N4, N5:** fehlende Tests für fünf Korrekturen; Text im Rollback-Dialog.

**Vorher schon da, mit behoben (M):** Das Formular hatte denselben Fehler wie die Zelle: Was über „Meier“ getippt war, überschrieb nach F5 ungefragt das „Lang“ eines Kollegen. `RowFormPanel` merkt sich je Feld, über welchem Wert getippt wurde.

**Dritter Durchgang** (`b06c3f53..18340cb6`): kein S, kein M, zwei K; damit endete die Schleife. Diese beiden letzten Korrekturen hat niemand mehr unabhängig geprüft:
- **P1:** Wer nach dem eigenen Schreiben sofort weitertippte, bekam „anderer Wert“ zu lesen: „1,50“ kam als „1,5“ zurück, und nach einem Commit hielt das Grid bis zum Neulesen noch den alten Wert. Verglichen werden jetzt Werte (`TableCellEdits.SameValue`), und das Grid übernimmt beim Commit die geschriebenen (`TableTab.Committing`).
- **P2:** Nach Tab aus einer Zelle mit ungültigem Wert war der gemerkte Ausgangswert weg.

## Nachtrag: Formular behält den Text (2026-12-25)
Entscheidung des Nutzers: „Bestätigen, Formular ändern“. Kommt ein Formularfeld beim Neulesen mit einem anderen Wert zurück, bleibt der getippte Text stehen. Darunter stehen der neue Wert und die Wahl „Meinen Text behalten“ oder „Neuen Wert nehmen“ (Esc nimmt ebenfalls den neuen).
- **Schreiben hält an,** bis gewählt ist. Das Feld verlassen oder noch einmal Ctrl+S gilt nicht als Wahl: Beides geschieht auch, ohne dass jemand den neuen Wert gelesen hat. Knöpfe statt Enter, weil Enter im mehrzeiligen Feld einen Umbruch macht.
- **„Behalten“ gilt für den gezeigten Wert** (`FormFieldView.OnKeep`): Kam seitdem noch ein anderer, fragt das Feld erneut.
- **Zeilenwechsel:** Ein Text, der nicht übernommen werden kann, geht mit der Zeile und wird genannt (`TakeTypedValues`); vorher verschwand er still, auch ein ungültiger.

## Fallen
- **`Setup<bool>` in bUnit gilt nicht für einen Aufruf mit `bool?`:** Er läuft im lockeren Modus durch und liefert `null`. Der Test sah dann ein Neulesen, das es so nicht gab.
- **`WorkspaceManager.LockAsync` tut bei einer beschreibbaren Verbindung nichts.** Tests zur Sperre brauchen eine Prod- oder schreibgeschützte Verbindung und ein `UnlockAsync` davor.
- **Zwei Fragen für denselben Workspace** gibt es seit A21 nicht mehr: Ein Schreiben wird abgelehnt, solange eine wartet.
