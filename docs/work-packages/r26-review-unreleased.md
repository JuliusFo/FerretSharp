# R26 Fehler, Tests und Doku nach dem Review aller Änderungen seit 3.84.0

Befunde: `docs/reviews/review-3.84.0-unreleased.md`. Branch `wp/r26-review-since-3.84`, setzt auf `fix/foreign-changes-overwritten` auf. Zweiter Teil des Nachtlaufs vom 2026-12-26. Hier stehen RS1 bis RS4 und RE1 bis RE5; RC1 bis RC3 und RE6 hat `fix-csharp-leftovers.md`, RS5 hat R28 (`r28-review-saved-state.md`).

## Was gebaut wurde
- **Neulesen nach einem Statement (RS1):** `StatementRunner.FinishAsync` schickt `TabCommand.ReloadAfterTyping`. Das Grid liest neu, sobald keine Zelle mehr offen ist (`FerretGrid.ReloadAfterTypingAsync`, `AfterEditing`, `WorkspaceLifecycle.WhenNotTypingAsync`), einmal, egal wie viele Statements endeten. Schreiben, Commit und Rollback nehmen weiter `Reload`: Sie fragen vorher.
- **Schlüssel (RS2):** `IEditableGrid.RowAt` gibt eine Zeile nicht heraus, deren Schlüssel seit ihrem Block geschrieben wurde (`KeyNowOf` über `ChangeTracker.KeysSince`, die Funktion einmal je Stand gebildet). Eingabe, Entf, Einfügen, „Wert setzen“ und das Zellmenü lehnen dann ab wie bei einer nicht geladenen Zeile. `OnCommitting` sucht die Änderung unter dem heutigen Schlüssel.
- **Neu gesehen (RS3):** `ChangeTracker.SeeAgain(rows)` für nur bearbeitete Zeilen; `SetCells` ruft es mit der gerade gelesenen Zeile auf, das Grid nach Ctrl+Z und Ctrl+Y mit den geladenen. Geschriebene bleiben außen vor: Das Grid hält direkt nach dem Schreiben noch die Werte von davor.
- **LOB-Editor (RS4):** `ChangeTracker.LobsWrittenAt` ist der letzte Zeitpunkt, zu dem ein LOB des Tabs geschrieben, zurückgenommen, committet oder zurückgerollt wurde. Hat der Editor davor gelesen, gilt der Wert des Trackers bzw. der Zeile als Referenz.
- **Log (RE1):** `SqlRedaction.WithoutLiterals` und `WithoutValues` zerlegen jeden Text; was ein Literal öffnet, weiß nur der Tokenizer.
- **Vorlage (RE2):** Kennt niemand eine Beziehung der Vorlage und lädt das Modell noch, sagt ein Hinweis, dass sie danach angewendet wird. Bis dahin ändert sich nichts am Tab.
- **Verbindungen (RE3, RE4), Zeitreise (RE5):** siehe Review.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- RS1: Bis die Zelle geschlossen ist, zeigt das Grid die Werte von vor dem Statement. Alternative: den Wert übernehmen und sofort neu lesen – mitten im Tippen landeten die nächsten Tasten im Grid.
- RE2: Ändert der Nutzer die Filterzeilen, während die Vorlage wartet, entfällt sie ohne weiteren Hinweis.
- RE3: Ein Fehler, den eine gespeicherte Verbindung schon hatte, hält das Speichern nicht mehr auf. Dialog und Import prüfen weiter für sich.

## Tests
- Core: `EditingTests`, `SqlRedactionTests`, `ConnectionManagerTests`, `ConnectionTemplatesTests`.
- UI: `FerretGridReadTests`, `GridEditingTests`, `TabViewReadTests`, `TimeTravelTests`. Sechs Tests erwarten nach einem Statement jetzt `ReloadAfterTyping`.

## E2E (2026-12-26)
Testinstanz mit eigener DB und verknüpftem Beispielprojekt.
- **RS1:** Ein `UPDATE` über rund 20 s im SQL-Tab, währenddessen eine Zelle derselben Tabelle geöffnet (Doppelklick mit echter Maus) und getippt. Nach dem Ende blieb der Editor samt Text offen; nach Enter war der Wert ausstehend und die Zeile des Statements neu gelesen.
- Nur durch Tests abgedeckt: RS2 bis RS4 und RE1 bis RE5. RS2 braucht einen Roundtrip von spürbarer Dauer, lokal ist das Neulesen zu schnell.
