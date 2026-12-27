# R26 Fehler, Tests und Doku nach dem Review aller Änderungen seit 3.84.0 → Release 3.85.0

Befunde: `docs/reviews/review-3.84.0-unreleased.md`. Branch `wp/r26-review-since-3.84`, setzt auf `fix/foreign-changes-overwritten` auf. Zweiter Teil des Nachtlaufs vom 2026-12-26. Hier stehen RS1 bis RS4 und RE1 bis RE5; RC1 bis RC3 und RE6 hat `fix-csharp-leftovers.md`, RS5 hat R28 (`r28-review-saved-state.md`).

## Was gebaut wurde
- **Neulesen nach einem Statement (RS1):** `StatementRunner.FinishAsync` schickt `TabCommand.ReloadAfterTyping`. Das Grid liest neu, sobald keine Zelle mehr offen ist (`FerretGrid.ReloadAfterTypingAsync`, `AfterEditing`, `WorkspaceLifecycle.WhenNotTypingAsync`), einmal, egal wie viele Statements endeten. Schreiben, Commit und Rollback nehmen weiter `Reload`: Sie fragen vorher.
- **Schlüssel (RS2):** `IEditableGrid.RowAt` gibt eine Zeile nicht heraus, deren Schlüssel seit ihrem Block geschrieben wurde (`KeyNowOf` über `ChangeTracker.KeysSince`, die Funktion einmal je Stand gebildet). Eingabe, Entf, Einfügen, „Wert setzen“ und das Zellmenü lehnen dann ab wie bei einer nicht geladenen Zeile. `OnCommitting` sucht die Änderung unter dem heutigen Schlüssel.
- **Neu gesehen (RS3):** `ChangeTracker.SeeAgain(rows)` für nur bearbeitete Zeilen, vor „Wert setzen“ (`GridEditing.Fill`) und nach Ctrl+Z und Ctrl+Y. Nur mit Zeilen, die nach dem letzten Schreiben oder Zurücknehmen kamen (`ChangeTracker.WrittenAt`, `IEditableGrid.IsCurrent`): Direkt danach hält das Grid noch die Werte von davor.
- **LOB-Editor (RS4):** `ChangeTracker.TryFollowLob` merkt sich je Zelle, wann ihr LOB geschrieben oder zurückgenommen wurde. Hat der Editor davor gelesen, gilt der ganze Wert, den der Tracker kennt. Kennt er keinen mehr (committet, zurückgerollt), lehnt der Editor mit Hinweis ab und behält den Text. Nie dient die Vorschau aus dem Grid als Referenz.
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

## Nachtrag: Code-Review (2026-12-26)
Eigener Reviewer-Agent über `fix-foreign-changes-overwritten` und R26, mit Tests nachgestellt.

**Erster Durchgang** (`1caeafba..69b94833`): 1× S, 5× K, alle bestätigt; fünf behoben, 5 ist eine Grenze.
- **1 (S), Fehler dieses Branches:** Die erste Fassung von RS4 galt für den ganzen Tab und nahm die Vorschau aus dem Grid als Referenz. Schrieb ein anderes Fenster irgendeine Zeile, während der LOB-Editor offen war, galt eine Änderung hinter Zeichen 200 als keine, und der Text eines Kollegen wurde ohne Frage überschrieben. Jetzt je Zelle und nur mit ganzen Werten.
- **2 (K):** „Wert setzen“ direkt nach ↶ nahm die Werte des zurückgenommenen Schreibvorgangs als Stand der Datenbank.
- **3 (K):** Das aufgeschobene Neulesen umging die Sperre für Tabs mit gelöschter Spalte (`TableTab.KeepsItsRows`, geprüft in `ReloadAsync`).
- **4 (K):** Ctrl+Z über 10.000 Zeilen suchte jede Zeile einzeln (gemessen 10 s, davon war die Hälfte schon vorher da). `RowBlocks.Places` bildet das Verzeichnis einmal, auch für das Neuzeichnen.
- **5 (K), Grenze, nicht behoben:** Setzt ein wiederholtes eigenes Statement einen Zeitstempel und folgt ein zurückgenommenes Löschen derselben Zeile, fragt das ↷ nach dem Ergebnis des eigenen Statements. „Überschreiben“ hilft. Die Alternative ließe fremde Änderungen durch.
- **6 (K):** Eine gespeicherte Verbindung mit altem Fehler durfte auch mit einem **anderen** falschen Wert gespeichert werden; verglichen wird jetzt das Feld (`ConnectionProfileValidator.SameField`).

**Zweiter Durchgang** (`69b94833..86e4529a`): kein S, 1× M, 3× K, alle behoben; die Befunde 1 bis 4 und 6 sind mit den Szenarien des Reviewers bestätigt weg.
- **7 (M):** Ein Tab, den eine gelöschte Spalte festhält, zeigte verworfene und geschriebene Änderungen weiter als ausstehend, weil das Kommando zum Neulesen geschluckt wurde. `FerretGrid.ReloadAsync` zeichnet jetzt neu, ohne zu lesen.
- **8 (K):** Änderte ein zweiter Schreibvorgang den Schlüssel, verlor `TryFollowLob` die Zelle; der Zeitpunkt zieht jetzt mit dem Schlüssel um.
- **9 (K):** Der LOB einer neuen Zeile, bei offenem Editor committet, wurde wegen des eigenen INSERT abgelehnt.
- **10 (K):** Nach einem PL/SQL-Block, der die Transaktion beendet hat, folgte der Editor dem Wert von davor; jetzt gilt er als unbekannt.
