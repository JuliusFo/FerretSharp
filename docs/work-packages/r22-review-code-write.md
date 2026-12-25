# R22 Fehler, Tests und Doku nach dem Tiefen-Review „C#-Code erzeugen und ins Projekt schreiben“
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-code-write.md`) in **einem** Paket. Fünfter Teil des Nachtlaufs vom 2026-12-25 (Auftrag: `fix-flaky-tests.md`); der Nutzer hat vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Branch `wp/r22-review-code-write`, setzt auf `wp/r21-review-clr-model` auf. Umgesetzt von zwei Agenten in getrennten Arbeitsbäumen (erzeugtes C#, Schreiben ins Projekt), danach zusammengeführt.

> **Bitte im eigenen Projekt nachsehen (GD1):** Konfigurationen, die FerretSharp früher erzeugt hat, können `HasDefaultValueSql` auf Pflicht-Spalten mit `bool`, Zahl, Enum oder `TimeSpan` enthalten. EF Core speichert dort statt `false` oder `0` den Default der Datenbank. Im Projekt nach `HasDefaultValueSql` suchen und nach dem Default entscheiden:
> - **Fester Wert** (`5`, `'J'`): bei diesen Typen die Zeile entfernen und den Default, falls gewünscht, als Initialisierer an die Property schreiben.
> - **Sequence (`….NEXTVAL`) oder anderer Ausdruck: die Zeile stehen lassen.** Ohne sie schreibt EF Core `0` in die Spalte, bei `decimal` auch in den Schlüssel (gemessen, Code-Review Befund 1).
> - Bei `DateTime` mit `SYSDATE`, Text und `Guid` ist sie richtig.

## Erzeugtes C#
**Entity und Property (GD1, GD8–GD10, GD13, GD14, GD19, GD20, GG3)**
- `PropertyCode`: kein `HasDefaultValueSql` mehr auf Pflicht-Typen, deren C#-Default ein echter Wert ist, wenn der Default der Spalte ein Literal ist; ein Hinweis nennt ihn. Was die Datenbank berechnet (Sequence, Funktion), behält die Zeile, mit eigenem Hinweis. `HasConversion<string>()` bleibt erhalten.
- `EntityCode`: Eine FK-Property hat den Typ des Schlüssels, auf den sie zeigt, sonst entfällt die Navigation mit Grund. Gilt auch für „Property kopieren“ und „Navigation kopieren“ in Spaltenansicht und Bericht. Tabellen anderer Schemas bekommen ihr Schema (`ClrModelMapping.DefaultOwner`).
- `ModelExport` nennt `RequiredMembers` und Enums mit ihrer Klasse.
- Namen neuer Entities: nur Buchstaben, Ziffern und `_`, keine Gerätenamen.

**Filter und Diagramm (GD2–GD6, GD18, GD-V1, GG4)**
- `LinqFilter` unterscheidet „die Spalte kann NULL sein“ von „die Property ist nullbar“ und „der Weg ist optional“. Was EF deshalb anders beantwortet, steht als Kommentar im Code und als Warnung daneben.
- Text als Parameter gegen CHAR wird auf beiden Seiten mit `TrimEnd()` verglichen.
- `QueryCodeBuilder` nennt Pflicht-Eltern ohne garantierten Constraint und Sortierspalten ohne Property.

**Werte (GD7, GD12, GD15, GD21, GG2)**
- `CSharpCode`: keine gerundeten Zahlen, keine verlorene Uhrzeit; unsichtbare und richtungsändernde Zeichen als `\uXXXX`. `HasData` mit Schatten-Properties schreibt den Typ dazu.

## Schreiben ins Projekt
**Wohin eine Zeile kommt (GW-1, GW-2, GW-15)**
- `FileEdits.InsertAfter` und `InsertInto` setzen hinter den Knoten bzw. die Klammer, auch wenn auf der Zeile mehr steht. Die Leerzeilen um Löschungen entscheidet erst `Build`, wenn alle Änderungen bekannt sind. Der Schluss-Check zählt auch Properties außerhalb eines Typs; Roslyn meldet sie nicht als Syntaxfehler.

**Welche Stelle gemeint ist (GW-5, GW-6, GW-10–GW-14, GW-16, GG1)**
- Neu `ConfigurationSites`: Von mehreren Konfigurationen gilt die des verknüpften Kontexts. Was nicht zu ihm gehört oder nicht zu unterscheiden ist, wird mit Datei und Zeile genannt. Zeilen eines Basiskontexts gelten; zwei verschieden benannte Klassen im selben Projekt gelten als eine geteilte Konfiguration.
- `CodeScan.PropertyCallsOf` findet Konfiguration in Formen, die FerretSharp nicht ändert. Vorher hieß es „konfiguriert keine Länge“.
- Eigene Git-Klone und Worktrees unterhalb des Arbeits-Klons werden nicht gelesen.

**Ganz oder gar nicht, und nur in dieses Ziel (GW-3, GW-4, GW-8, GW-9, GG5–GG7)**
- `CodeChangeWriter` setzt bei einem Fehler zurück, was er schon geschrieben hat. Gelingt das nicht, steht die Datei als `NotRestored` mit Grund in der Liste.
- `ProjectCodeChange.WriteAsync` prüft Branch und „verknüpfter Klon“ direkt vor dem Schreiben; die Ansicht plant neu, wenn sich das Modell beim Lesen des Klons geändert hat.
- Ordner werden ohne Links verglichen (`UserFolderPaths.SameFolder`). git startet nicht, wenn der Klon auf eine fremde Freigabe führt.

**Abweichungen (GD16, GD17)**
- `ModelDrift` ändert nur, was die Zeile meldet. `PropertyCode` und `ColumnTypeCheck` ordnen Typen gleich zu.

## Messungen
EF Core 8.0.34 mit `Oracle.EntityFrameworkCore` 8.23 gegen Oracle Free 23 in einem eigenen Container.

| Frage | Ergebnis |
|---|---|
| Insert mit `false`, `0`, Enum 0, `0m`, `TimeSpan.Zero` und `HasDefaultValueSql` (GD1) | gespeichert wird jedes Mal der Default der Datenbank; nullbar wird aus `null` der Default |
| Sequence-Default ohne Zeile (Code-Review Befund 1; `ValueGenerated` im Modell und Text des INSERT, ohne Datenbank) | Schlüssel `int`/`long` `OnAdd` (Konvention), `decimal` `Never`; normale Spalte bei allen drei `Never`. Bei `Never` steht `0` im INSERT |
| Sequence-Default mit `HasDefaultValueSql` (ebenso) | überall `OnAdd`: `0` bleibt aus dem INSERT und kommt per `RETURNING` zurück, ein gesetzter Wert wird geschrieben |
| Pflicht-Navigation (GD3) | `INNER JOIN`, die verwaiste Zeile fehlt; hinter einem optionalen Elternteil `LEFT JOIN` |
| `!x` über eine optionale Navigation (GD4) | mit Converter kommt die Zeile ohne Elternteil mit, bei `NUMBER(1)` nicht; `== false` und `!= true` sind immer richtig |
| `== null` auf eine nicht nullbare Property (GD5) | wird `0 = 1`, `!= null` entfällt; auch ein Cast auf `decimal?` und `EF.Property<decimal?>` helfen nicht |
| `int` für `long`, `double` oder `byte` in `HasData` (GD7) | Ausnahme beim Modellbau, ein Cast behebt es |
| Enum als Text ohne `HasConversion<string>()` (GD8) | `InvalidCastException` |
| FK `long` gegen Schlüssel `int` (GD9) | das Modell baut nicht |
| Text-Parameter gegen CHAR(5) (GD-V1) | findet `'AB   '` nicht, Literal und Liste schon; `TrimEnd()` auf beiden Seiten findet sie |
| 1.001 Werte in einer Liste (GD-V2) | der Provider teilt sie, kein Fehler |
| `DateOnly` auf einer `DATE`-Spalte (GD15) | vom Provider nicht abgebildet (Modellfehler bzw. ORA-01861) |
| Zuordnung von Jahr-Monat-Intervall, `BOOLEAN`, lokaler Zeitzone (GD17) | `string`, `bool`, `DateTime`; nur die Zuordnung, keine gelesene Zeile |
| git nach dem Zeitlimit | `cmd\git.exe` startet ein zweites `git.exe`, das `Kill()` überlebt; der Baum-Kill beendet beide |

## Folgen nach dem Update
- Der Export hat neue Felder: Jedes verknüpfte Projekt wird einmal neu gelesen (`ModelExport.CurrentFormatVersion` 5, gemeinsam mit R21). Modelldateien bleiben lesbar, das neue Feld ist optional.

## Nicht nachgestellt
- **GW-17:** Eine Datei mit ungespeicherten Änderungen in Visual Studio ist von außen nicht zu erkennen; es gibt nur den Satz im Tooltip.
- **Nur am Code, Test erst mit dem Fix:** GW-7, GW-11, GD19, GD13 für eine vorhandene Klasse, GD9 für kopierte Properties und Navigationen, halbe Surrogate (GG2).
- **Test vorhanden, ein roter Lauf am alten Code nicht festgehalten:** GD16, GW-5, GW-6, GW-9, GW-13, GW-14, GW-16, GG5–GG7, das Nachholen der Konfigurationszeile (GW-3) und `[Required]` nach einem Typwechsel.
- **Nicht gemessen:** dass git selbst auf die fremde Freigabe zugreift (GG6); dass der Provider eine Zeile mit den Typen aus GD17 liest.
- **GG7** ist unter Windows übersprungen (Symlinks brauchen Rechte) und lief nur unter Linux.

## Offen
- **GD9:** Designer und „Ins Projekt“ kennen den Fremdschlüssel einer neuen Spalte nicht und schreiben für `NUMBER(10)` weiter `long`. „Navigation kopieren“ nennt dann den Grund.
- **GD13:** In eine vorhandene Klasse kommt kein `using` für ein neues Enum, nur ein Hinweis.
- **GD14:** Verschachtelte Converter (`Kunde.JaNein`) stehen im Export ohne ihre Klasse.
- **GW-12:** Zeilen in Basisklassen, Extension-Methoden und Lambdas ohne Block werden genannt, nicht geändert.
- **GW-14:** Attribute anderer Entities, die eine gelöschte Property nennen, fehlen in den Hinweisen.
- **GG1:** Klassen, die selbst wie ein Schlüsselwort heißen (`new event`), kompilieren nicht; ohne praktischen Fall.
- **GG5:** `subst` und Netzlaufwerk gegen UNC gelten als verschiedene Ordner.
- **Nullbare Spalte mit Default:** Ein bewusst gesetztes `null` wird zum Default der Datenbank (gemessen), weil `HasDefaultValueSql` dort bleibt.

Die Reste stehen in `docs/backlog/clr-model.md` („R22“) und `docs/backlog/bugs.md`, bis auf GG1 und die nullbare Spalte.

## Prüfung
- Core.Tests und UI.Tests auf dem zusammengeführten Stand grün.
- `dotnet build -warnaserror` und die Integrationstests zu Filter, Diagramm, LINQ-Konsole, ModelHost und Beispiel-Solution liefen grün auf dem Zweig für das erzeugte C#, vor dem Zusammenführen.

## E2E

<!-- E2E -->

Vorgesehen; was oben nicht als geprüft steht, ist offen:
1. Tabelle mit `CHAR(1) DEFAULT 'J' NOT NULL` ohne Entity, Spaltenansicht „C# · Entity“: Der Hinweis ist lesbar, keine Default-Zeile.
2. Diagramm mit Pflicht-Elternteil ohne Constraint: Hinweis im C#-Bereich, Länge und Umbruch ansehen.
3. Filter „≠“ auf eine Spalte mit NULL, deren Property nicht nullbar ist, „In Konsole öffnen“: Kommentar über der Abfrage, Meldung, die Abfrage läuft.
4. Verknüpftes Projekt nach dem Update: Das Modell wird einmal neu gelesen.
5. Spalte im Designer anlegen und ausführen, Vorschau offen lassen, im Arbeits-Klon den Branch wechseln, „Ins Projekt schreiben“: Meldung, neuer Branch im Kopf, nichts geschrieben; der zweite Klick schreibt.
6. Vorschau öffnen und sofort „Schema neu laden“: Diff und Häkchen passen am Ende zusammen, der Knopf ist wieder frei.
7. Eine der Dateien während des Schreibens sperren: Die Liste zeigt „Nicht geschrieben“, `git status` ist sauber.
8. Datei in Visual Studio mit ungespeicherter Änderung offen (GW-17): ansehen, was Visual Studio fragt.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
**Erzeugtes C#**
- **GD1:** Bei einem festen Default nennt ein Hinweis ihn; ein berechneter (Sequence, Funktion) bleibt als `HasDefaultValueSql`, dann speichert EF Core für `0` und `false` den Wert der Datenbank. Alternative für feste: `= true` oder `= 5` gleich an die Property schreiben (geht nur bei einfachen Literalen).
- **GD3:** Ein Hinweis nennt die fehlenden Zeilen. Alternative: ohne garantierten Constraint über den Context lesen (`db.Kunden.Where(…).FirstOrDefault()`); gleiche Zeilen wie das SQL, längerer Code.
- **GD5:** „≠“ bleibt mit Kommentar stehen. Alternative: die Bedingung ganz auslassen.

**Schreiben ins Projekt**
- **GW-3:** Schon geschriebene Dateien werden zurückgesetzt. Alternative: stehen lassen und nennen.
- **GW-6:** Sind mehrere Konfigurationen nicht zu unterscheiden, wird die Klasse geschrieben und die Konfiguration nur genannt. Alternative: die ganze Änderung sperren.
- **Einzelne Konfiguration (Code-Review, Befund 2):** Gehört sie nach Tabelle oder Registrierung zu einem anderen Kontext, wird sie nur genannt. Registriert der verknüpfte Kontext sie selbst, gilt sie immer; liest er sie aus einer Assembly, gelten nur Klassen aus deren Projekt, bei unbekannter Assembly jede, die keine andere Tabelle nennt. Alternative: trotzdem schreiben, mit Hinweis.
- **GW-9:** Hat sich der Klon seit der Vorschau geändert, kommt eine neue Vorschau, und der zweite Klick schreibt. Alternative: eine Rückfrage im Dialog.
- **GW-11:** Submodule gehören zum Arbeits-Klon. Alternative: wie eigene Klone überspringen.
- **GG6:** Ein Ordner, der als Arbeits-Klon gewählt ist, gilt als vertraut: `filter.<x>.clean` in seiner `.git/config` kann bei `git status` ein Programm starten. Das war schon so und ist nicht geändert. Alternative: ohne `git status`, dann ohne Hinweis auf nicht committete Änderungen.

## Nachtrag: Code-Review

Review von `f580fe98..92eb5df1`: 1 S, 3 M, 5 K, alle bestätigt. Zu jedem Fix scheitert mindestens ein Testfall am Code davor.

| Nr. | Schwere | Befund | Stand |
|---|---|---|---|
| 1 | S | Ohne `HasDefaultValueSql` speicherte EF Core bei einem Sequence-Default `0`, auch im `decimal`-Schlüssel | behoben: Nur bei einem Literal (Zahl, Text, `INTERVAL '…'`, `TRUE`/`FALSE`; auch in Klammern) entfällt die Zeile, Ausdrücke behalten sie mit eigenem Hinweis. Empfehlung oben, Review und CHANGELOG berichtigt |
| 2 | M | Eine einzige Konfigurationsklasse oder eine Hilfsmethode eines anderen Kontexts bekam die neue Zeile ohne Hinweis | behoben: `ConfigurationSites` prüft auch die einzelne Klasse (nur von einem anderen Kontext registriert, andere Tabelle) und jede Methode eines anderen Kontexts; der Scan liest alle Kontexte |
| 3 | M | `HasConversion<string>()` ging bei `Guid`, Zahlen und anderen Typen verloren, auch über den Fremdschlüssel | behoben für alle Typen außer `char` und `Uri`, die der Provider ohnehin als Text speichert (gemessen) |
| 4 | M | Submodule eines Worktrees wurden nicht gelesen | behoben: Worktree ist nur `…/worktrees/<name>`. Ein übersprungener Klon wird auch genannt, wenn keine Konfiguration gefunden wurde |
| 5 | K | Der Knopf blieb gesperrt, wenn das Modell während der neuen Planung beim Schreiben wechselte | behoben: `ProjectCodeChangeView.WriteAsync` plant dann noch einmal |
| 6 | K | Zwei gelöschte Member in einer Zeile: „touch the same text“ | behoben: `FileEdits` fasst Nachbarn in `Build` zusammen; bleibt nichts übrig, geht die ganze Zeile. Zufallstest des Reviews mit geteilten Zeilen: 0 von 56.683 gesperrt, vorher 1.398 |
| 7 | K | Hinweis und `using` für eine Navigation, die es nicht gibt | behoben: `EntitySuggestion.Principals` nennt nur geschriebene Navigationen |
| 8 | K | Weiches Trennzeichen, U+180E und Tag-Zeichen standen roh im Literal | behoben: jedes Zeichen der Kategorie `Format` als Escape, außer ZWJ und ZWNJ |
| 9 | K | Der git-Schutz deckt `include.path` und `alternates` nicht | nicht behoben: Der CHANGELOG sagt jetzt, was geprüft wird; der Rest steht im Backlog |
| – | – | Offen aus dem Review: `GitFolder.Branch` fing keine `ArgumentException` | behoben, ebenso in `Commit` |

Zweiter Durchgang (`aff79179..3a91f326`): 2 M, 1 K, alle bestätigt, dazu ein Punkt aus der Umsetzung.

| Nr. | Schwere | Befund | Stand |
|---|---|---|---|
| A | M | Mit `ApplyConfigurationsFromAssembly` im verknüpften Kontext galt jede Klasse des Klons als seine | behoben: `typeof(X).Assembly`, `GetType().Assembly` und `Assembly.GetExecutingAssembly()` werden dem Projekt zugeordnet. Eine Klasse aus einem anderen Projekt wird nur genannt; eine nicht erkannte Assembly bleibt „kann sie haben“ |
| B | M | Ein Literal mit Kommentar (`'J' /* ja */`; `DATA_DEFAULT` behält ihn, gemessen gegen Oracle 23) galt als berechnet | behoben: gelesen mit `SqlTokenizer`, auch `q'[J]'`; Kommentare vor und hinter dem Default stehen nicht mehr im Code |
| C | K | Hinweise bei Defaults, die nichts ändern | behoben: `NULL` gilt bei jedem Typ als kein Default (`MODIFY … DEFAULT NULL` liefert es, gemessen); Zahlen werden als Zahl verglichen, `FALSE`, `N'N'` und ein Intervall von null erkannt |
| – | – | `TimeSpan` mit `HasConversion<long>()` und andere Zieltypen ohne eigenen Converter gingen verloren | nachgestellt und behoben: Jeder Zieltyp bleibt, außer der Provider speichert ihn ohnehin so (gemessen für Text-, Ganzzahl- und Listentypen) oder es ist ein Enum als Zahl |

Zu Befund 6 bleibt: Kommt an die Stelle einer gelöschten Property in einer geteilten Zeile eine neue, stehen dort ein bis zwei Leerzeichen zu viel.
