# R34 Test-Review: wacklige Tests und eine Zufallsstichprobe → Release 3.85.0
Auftrag des Nutzers (2026-12-27, in der Nacht der Reviews R29 bis R33): „häng das Test-Review noch hinten dran“. Anlass war die rote CI von R30, zweimal hintereinander mit verschiedenen Tests, die R30 nicht berührt. Branch `wp/r34-review-tests`.

## Teil 1: Tests, die unter Last scheitern
Nachgestellt mit der vollen UI-Suite fünfmal zugleich (32 Kerne). **Vorher scheiterte in jedem der fünf Läufe etwas, zusammen 15-mal; danach zweimal in 25 Läufen,** beide Male `SchemaCompareServiceTests`, dessen Ursachen ebenfalls behoben sind.

| Test | Ursache | Lösung |
|---|---|---|
| `ProjectCodeChangeViewTests` (4 Tests) | 5 s Wartezeit von bUnit reichen auf einer belasteten Maschine nicht für den ersten Roslyn-Lauf | 30 s in `BunitSetup`; ein grüner Test wartet nicht länger |
| `FerretGridReadTests` (4 Tests) | Feld gefunden, neu gezeichnet, Ereignis ins Leere | Finden und Tippen in einem Schritt auf dem Dispatcher (wortgleich mit R29) |
| `ServerLoadPageTests` (rot in der CI) | Assert auf einen Zwischenstand: Der Dienst setzt den Fehler kurz vor „gestoppt“ | beides in derselben Wartebedingung |
| `StatementRunnerTests.Two_statements_at_once…` | Der Lauf wartet höchstens 1 s auf den Verlauf | Grenze je Instanz, im Test höher |
| `DetailPaneViewTests.A_followed_row_waits…` | 300 ms Verzögerung in Echtzeit | falsche Uhr (`DetailPaneView.Time`) |
| `SchemaCompareServiceTests.A_cancelled_comparison…` | **Fehler in der App:** Ein abgebrochener oder durch andere Seiten abgelöster Vergleich, der spät endet, übernahm die Matrix des neuen, der dann kurz ohne dastand | `SchemaCompareService` lässt einen überholten Durchgang nichts mehr rechnen |
| `SchemaCompareServiceTests.A_run_reads_every_side…` | Zwei Seiten lesen nebeneinander, der Dienst gehört aber einem Thread | Test läuft auf `UiThread` |
| `FerretGridReadTests.The_columns_are_not_relabelled…` (2 Tests), sobald die Klasse allein läuft | Grids entstanden, bevor die Anzeige das C#-Modell kannte; dessen Ankunft zählte als die geprüfte Änderung | `TestApp.OpenWithProjectAsync` wartet auf die Anzeige; ein Neubeschriften, das den Editor offen lässt, zählt nicht |
| `ServerLoadTests.A_statement_another_session_runs…` (Integration, rot in der CI von R32) | Die kleine CI-Datenbank verdrängte den Cursor, bevor die Seite nach dem Schema fragte; in der CI gesehen, nicht nachgestellt | noch einmal ausführen, wie der Test es beim Plan schon tut |
| `ServerLoadTests.A_lock_wait_names_its_blocker…` (Integration, rot in der CI) | Oracle nannte zuerst einen anderen Blockierer als den Halter der Sperre; in der CI gesehen, nicht nachgestellt | auf den Halter warten |
| `AppTraceSourceTests.Statements_name_the_lines…` (Integration, rot in der CI) | `Task.Delay(1)` in der Test-App war vor dem `await` vorbei, der Aufrufer stand noch auf dem Stack; nachgestellt | `Task.Yield()` |
| `ModelHostProcessTests`, `AtomicJsonFileTests` (Core, fünf Suiten zugleich) | 30 s für einen Prozessstart; Warten auf die Schreibvorgänge **aller** Tests | 2 min bzw. 1 min |

`SqlViewScriptFileTests` (der erste rote Lauf) ließ sich in 1.200 Läufen unter Windows und 3.200 unter Linux nicht nachstellen. Das Log zeigt genau ein Neuzeichnen ohne neuen Text; das passt zu einem abgelehnten Lesen ohne Wiederholung, und die gibt es seit R31. Bewiesen ist es nicht.

## Teil 2: Zufallsstichprobe
Ein Skript brach 30 zufällige Stellen in `Core` und `UI/State` (ein Operator oder Wahrheitswert je Lauf, ohne Löschen, Prozesse und Geheimnisse) und ließ beide Unit-Suiten laufen. Ein Bruch, den nur ein wackliger Test fing, zählt als unbemerkt.

- **18 von 30 bemerkt**, meist von mehreren Tests.
- **Eine** Stelle prüft nur die Integration (`OraclePlans`, tatsächlicher Plan), **eine** hatte keine Wirkung (`SqlConditions`).
- **Zehn Lücken, acht jetzt mit Test:** Werte aus Prod beim Wiederholen einer Kopie maskieren (`RedoStatementAsync`), Unterstrich in Markdown-Zellen, Rang des letzten Code-Treffers, Bind-Typ unabhängig von Groß/Klein (`SqlStart.WithType`), Herkunft der Modelldatei während des Neulesens, Laufzeit bei genau einer Stunde, aufgefüllter CHAR-Schlüssel in einer Tabelle, die auf sich selbst verweist (`SelfReferenceOrder`), Name am Ende einer nicht lesbaren Quelldatei (`CodeScan`). Ohne Test bleiben zwei ohne spürbare Folgen: der Hinweis bei exakt der Grenzlänge eines Links (`LinkCopy`) und ein gespartes Lesen beim Zeigen auf eine Pseudospalte (`SqlSchemaHover`).

Zuerst standen hier 23 bemerkte Brüche: Fünf davon hatte nur ein wackliger Test gefangen; der Code-Review und ein zweiter Lauf zeigten es.

30 Brüche sind eine kleine Stichprobe: Der wahre Anteil unbemerkter Brüche liegt grob zwischen einem Fünftel und der Hälfte.

## Nachtrag: Code-Review
Ein eigener Reviewer am Stand `75a705d4`: 0 S, 3 M, 6 K. Alles behoben.
- **M: Der Fix am Schema-Vergleich deckte nur „abbrechen und neu vergleichen“ ab,** nicht das Wählen anderer Seiten.
- **M: Sein Test war auch ohne den Fix grün.** Der neue hält beide Durchgänge an und ist mit der alten Bedingung jedes Mal rot.
- **M: `FerretGridReadTests` scheiterte, sobald die Klasse allein lief** (Tabelle oben).
- **K:** Grenze in `ServerLoadTests`, eine Regel ohne Beleg gestrichen, Vorschläge als solche markiert, Zahlen der Stichprobe, eine Liste ohne Sperre im Test.

## Offen
- `TimePointDialogTests.A_time_in_the_future…` war unter Last zweimal rot, allein in 12 Läufen nie (Backlog).
- Komponenten (`.razor`) und JavaScript waren nicht in der Stichprobe.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- 30 s statt 5 s Wartezeit in den Komponententests. Alternative: niedriger, dann wieder rot unter Last.
