# Review aller Änderungen seit 3.84.0 (2026-12-26)

Teil des zweiten Nachtlaufs. Auftrag des Nutzers: Fehler und Reviews in vier Blöcken, jeder als eigener PR, kein Merge. Anlass: Seit 3.84.0 sind über 200 Korrekturen aus zwei Nächten und drei neue Funktionen unveröffentlicht. Jeder Branch hatte sein eigenes Review, das **Zusammenspiel** hatte niemand gelesen, und eine Korrektur der ersten Nacht hatte selbst einen schweren Fehler eingebaut (Nachkommastellen in erzeugtem C#, #297).

Drei Agenten nach Bereich, nur lesend, auf `1caeafba`; Umfang `git diff v3.84.0..1caeafba -- src`:
- **RS** – Schreiben, Transaktionen, Sessions, Zustand der Oberfläche
- **RC** – C#-Modell, Verwendung, erzeugtes C#, „Ins Projekt“, ModelHost
- **RE** – Eingaben von außen, Schutzmechanismen, Beziehungsfilter (WP-80), Workspace-Leiste (WP-121)

„Statements der App“ und Serverlast (WP-45) hat das eigene Tiefen-Review R27, Speichern und Wiederherstellen R28.

**Ergebnis:** kein S, 7× M, 7× K. Ein neuer Fehler vom Kaliber der ersten Nacht wurde nicht gefunden. RC1 ist ein Rückschritt gegenüber 3.84.0, die übrigen sind Lücken: Eine Korrektur deckt einen Weg ab, der Nachbarweg fehlt. Umgesetzt als R26 (Branch `wp/r26-review-since-3.84`, Protokoll `docs/work-packages/r26-review-unreleased.md`, Release 3.85.0), Teile in R28 und `fix-csharp-leftovers.md`.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram. Belege: jeder Befund am Code nachgelesen; die Tests zu RS und RE entstanden mit den Korrekturen, gegen Oracle lief dafür nichts eigens.

## Teil A – Befunde

| # | | Befund | Umgesetzt in |
|---|---|---|---|
| RS1 | M | Endet ein langes Statement oder DDL, während im selben Workspace in eine Zelle getippt wird, las das Grid neu und beendete die Eingabe ohne ein Wort. Gefragt wurde nur vor dem Start | R26: `TabCommand.ReloadAfterTyping`, das Grid wartet auf die offene Zelle |
| RS2 | M | Direkt nach dem Schreiben eines geänderten Schlüssels, bis zum Neulesen, hält das Grid die Zeile unter dem alten Schlüssel. Ein Wert hing dann an einer Zeile, die es nicht gibt, oder landete bei einer Kette von Schlüsseln auf einer anderen | R26: `FerretGrid.KeyNowOf`, die Zeile gilt bis zum Neulesen als nicht geladen |
| RS3 | M | „Wert setzen“ auf nicht geladenen Zeilen und Ctrl+Y nach F5 verglichen mit dem Stand vor F5. Der alte Wert galt als „unverändert“, und in der Datenbank blieb der des Kollegen | R26: `ChangeTracker.SeeAgain` |
| RS4 | M | Schreibt ein anderes Fenster einen LOB, während dessen Editor offen ist, stand die Zeile mit sich selbst in Konflikt; der alte Text, noch einmal getippt, galt als „unverändert“ | R26: `ChangeTracker.TryFollowLob` |
| RS5 | K | Nach einer beantworteten Frage („Verwerfen und trennen“, angehefteter Workspace) fragt niemand noch einmal nach offenen Zellen | R28, in denselben Zeilen |
| RC1 | M | **Rückschritt:** Schreibt eine Namenskonvention die Tabellennamen um (`ToTable("Auftrag")` wird `AUFTRAG`), hielt „Ins Projekt“ die einzige, richtige Konfiguration für die eines anderen Kontexts und schrieb ihre Zeilen nicht | `fix-csharp-leftovers` |
| RC2 | K | Eine verneinte Bedingung über einen optionalen Elternteil verliert in LINQ Zeilen mit NULL, ohne Hinweis | `fix-csharp-leftovers` |
| RC3 | K | Eine neue Entity übernimmt den Typ eines Schlüssels, der kein Enum ist, ohne `using` oder Hinweis | `fix-csharp-leftovers` |
| RE1 | M | Im Prod-Log blieb ein Wert zwischen typografischen Anführungszeichen (`’…’`, aus einem Dokument eingefügt) stehen: Eine Abkürzung vor dem Maskieren kannte nur die geraden | R26: `SqlRedaction` ohne Abkürzung |
| RE2 | M | Eine Vorlage über eine Beziehung des C#-Modells ging für immer aus, wenn das Modell noch lud, und das Grid zeigte alle Zeilen (wie OL1 in R23, dort nur für Links behoben) | R26: `FilterBar.ApplyPresetAsync` wartet |
| RE3 | K | Eine Verbindung, die vor einer neuen Regel gespeichert wurde, verhinderte das Umbenennen ihrer ganzen Gruppe und jeden Import, der sie überschreibt | R26: `ConnectionManager.SaveChangesAsync` |
| RE4 | K | Der Benutzer `/` (Anmeldung des Betriebssystems) ist im Dialog erlaubt, beim Import nicht | R26: `ConnectionTemplates.LooksLikeLogin` |
| RE5 | K | Zeitreise aus einem Link-Tab, der noch auf das Modell wartet, übersprang die Prüfung seines Filters | R26: `OpenTimeTravel(…, fit)` |
| RE6 | K | Der NULL-Hinweis in LINQ zu „hat keine“ nannte die falsche Richtung | `fix-csharp-leftovers` |

Schon in 3.84.0, beim Lesen gefunden und in `fix-csharp-leftovers` geprüft: ein eingebauter Converter ohne parameterlosen Konstruktor als `HasConversion<…>()`, ein zweites `[Column]` beim Umbenennen.

## Ohne Befund geprüft (Auszug)
- **Schreiben:** erneut gestellte Fragen (`CommitShown`, `RollbackShown`, `LeaveRequest.Shown`), Entscheidungen je Schreibversuch, aufgegebene Sessions (`run.Stale`), Auswahl über Neulesen hinweg, Fokusrückgabe aus R25.
- **C#:** Zahlen, Escapes, Schlüsseltypen, Zurücksetzen beim Schreiben ins Projekt; kein neuer Weg zu einem falschen „ungenutzt“.
- **Außen:** kein Weg an der Lesesperre oder der Prüfung von Agenten-SQL vorbei; das SQL des Beziehungsfilters (NULL, `NOT EXISTS`, mehrspaltige Schlüssel, `AS OF`); keine Stelle übergeht `FilterCondition.Relation`.

## Nicht gelesen
`SqlResultGrid`, `ColumnInspector`, CSS und die Tests nur stichprobenweise; `SqlAnalysis`, `RolloutService` und `dom.js` nur überflogen. EF Core 8, 9 und 10 nur am Code.
