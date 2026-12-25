# ADR 0050: Designer-Änderungen ins C#-Projekt – Roslyn im Core, Schreiben nur in den Arbeits-Klon

- Status: akzeptiert
- Datum: 2026-11-12
- Paket: WP-41 (`docs/work-packages/wp-41-designer-to-code.md`)

## Kontext

Das Projekt des Nutzers ist DB-first von Hand: erst die Tabelle ändern, dann Entity und `IEntityTypeConfiguration` nachziehen. Der Designer (WP-23) zeigte für neue Spalten bisher Zeilen zum Kopieren, „Entity aus Tabelle“ eine ganze Klasse. Mit WP-41 schreibt FerretSharp zum ersten Mal in das Repository des Nutzers. Dafür muss es die Klasse, die Property und die Konfiguration im Quelltext finden – auch wenn der Build gerade kaputt ist – und darf nichts außer den gewollten Stellen verändern.

## Entscheidung (des Nutzers, 2026-11-12, Plan bestätigt)

- **Roslyn im Core, nur Syntax.** `Microsoft.CodeAnalysis.CSharp` (5.9) parst die Dateien des Arbeits-Klons. Kein Kompilieren, kein `MSBuildWorkspace`: Der braucht MSBuild und Design-Time-Builds der ganzen Solution (Minuten bei 425 Entities), und ein kaputter Build störte die Analyse. Dateien werden über ihre Bezeichner gefunden (Wörter wie der Entity-Name), nicht über ihren Namen und nicht über den Index aus WP-40 – der ist höchstens ein Hinweis.
- **Text-Änderungen statt neu gedruckter Syntax.** Roslyn liefert die Stellen, geändert werden nur diese Spannen (`TextChange`); Einrückung, Kommentare und Formatierung der Datei bleiben, wie sie sind. Kodierung (UTF-8/UTF-16, mit oder ohne BOM), Zeilenenden und Einrückungseinheit werden aus der Datei gelernt; eine Datei, die nicht UTF-8 oder UTF-16 ist, wird nicht angefasst. Ergäbe eine Änderung mehr Syntaxfehler als vorher, wird nichts geschrieben.
- **ModelHost bleibt bei Roslyn 4.11** über eine `VersionOverride`: Die transitive Festlegung (`CentralPackageTransitivePinningEnabled`) zöge ihn sonst auf 5.9, und ab 4.12 lädt Roslyn in .NET 8 nicht (`System.Reflection.Metadata` 9.0). Die App liefert beide aus, getrennt im Ordner `modelhost`.
- **Ziel ist nur der aktive Arbeits-Klon der Gruppe** (WP-40), und nur einer, der das verknüpfte Projekt am selben relativen Pfad hält. Nie der verknüpfte Branch-Klon einer Verbindung: Der muss dem Stand der DB entsprechen und wird gepullt. Warnung (nicht blockierend), wenn der Arbeits-Klon auf dem Branch eines verknüpften Klons der Gruppe steht, und für Dateien mit nicht committeten Änderungen (`git status`).
- **Erst DB, dann Code.** Die Vorschau zeigt der Designer-Reiter „C#“ vor dem Ausführen; geschrieben wird erst, wenn das DDL gelaufen ist (Spaltenansicht, „Ins Projekt schreiben“).
- **Nur, was das Projekt konfiguriert.** Facetten (Länge, Stellen, NULL) werden angepasst, wo sie stehen (`HasMaxLength`, `HasPrecision`, `HasColumnType`, `IsRequired`, `[MaxLength]`, `[StringLength]`, `[Precision]`, `[Column(TypeName)]`, `[Required]`, `?` am Typ); fehlt eine, kommt keine dazu – wie der Abgleich in WP-27. Umbenennen und Typwechsel werden in der ersten Stufe nur genannt.
- **Neue Tabellen (zweite Stufe, auf Wunsch des Nutzers im selben Paket):** zwei neue Dateien dort, wo die meisten Entities bzw. Konfigurationen liegen, im Stil der Dateien dort; `DbSet` nur, wenn der Kontext DbSets hat (als Kopie des letzten); Registrierung mit `ApplyConfiguration` nur, wo der Kontext einzeln registriert, nichts bei `ApplyConfigurationsFromAssembly`. Die Gegenseite einer Navigation wird nur als Hinweis genannt. Alte Projektformate (`Compile Include`) bekommen eine Warnung, die `.csproj` bleibt unverändert.

## Folgen

- Schreiben: alle Dateien werden vorher geprüft – strikt unter dem Arbeits-Klon, kein Link (Junction, symbolischer Link) auf dem Weg, eine geänderte Datei noch mit dem Hash der Analyse, eine neue noch nicht vorhanden; geht eine nicht, wird keine geschrieben. Dann je Datei über eine temporäre Datei daneben und Verschieben; eine neue Datei nie über eine, die inzwischen entstanden ist. Kein Build, kein Commit.
- `git status` läuft mit `core.fsmonitor=false` (die Konfiguration eines Repositories könnte dafür ein Programm nennen), `GIT_OPTIONAL_LOCKS=0` und Zeitlimit; fehlt git, sagt die Vorschau, dass diese Prüfung entfällt.
- Namen aus der Datenbank gelangen nur über `CSharpCode.String`/`CSharpCode.Identifier` bzw. die Prüfung der Modelldatei (`ModelFileCheck`) in den Code; der Syntax-Check nach der Änderung ist eine zweite Sicherung.
- Die App wird um die Roslyn-Assemblies größer (Satelliten nur en/de).

## Nachtrag WP-104 (2026-12-05): der Unterschied Modell ↔ Datenbank als Quelle

Entschieden vom Nutzer (2026-12-05, Protokoll `docs/work-packages/wp-104-table-to-code.md`):

- **Quelle ist der Unterschied, nicht der Entwurf.** Neben dem Designer (der Umbenennungen sicher aus seinem Entwurf kennt) baut `ModelDrift` aus dem Abgleich (`ClrModelMapping.Issues`, `ColumnTypeCheck`) dieselben `ColumnChange`s, die `EntityCodeChanges.Plan` bekommt – egal, ob die Tabelle im SQL-Editor, im Schema-Vergleich, per Migration oder von Kollegen geändert wurde. Scan, Vorschau, Arbeits-Klon und Schreiben bleiben wie oben.
- **Die Richtung ist offen:** Ein Unterschied kann heißen „DB ist weiter“ oder „DB ist hinter dem Code“. Deshalb je Unterschied ein Häkchen; vorgewählt sind Hinzufügen, Facetten, Typ und ein eindeutiges Umbenennen-Paar, Entfernen nie. Nach dem Code-Review (Entscheidung des Nutzers, 2026-12-05): ein Paar nur, wenn seine Spalte neu ist (kam, während die App lief, `ClrModelMapping.NewColumns`) – eine alte Spalte ohne Property ist eher eine, die der Code nicht nutzt. Nicht vorgewählt ist auch ein `bool` ohne Konverter auf einer Textspalte (eher ein vergessener Konverter).
- **Umbenennen ohne Designer** ist ein Paar „Property ohne Spalte“ + „Spalte ohne Property“; es zählt, wenn Typ, Länge und Stellen passen (NULL darf abweichen, die Facette kommt dann mit) und jede Seite genau einen Kandidaten hat. Sonst wählt der Nutzer in der Zeile „umbenannt zu …“.
- **Umbenennen schreibt nur den Spaltennamen** (`HasColumnName` bzw. `[Column]`, wie die Entity es hält; nichts, wenn die Namenskonvention den neuen Namen schon trifft). Die Property behält ihren Namen – Verwendungen umzubenennen braucht ein semantisches Modell, das der Core nicht hat; die Vorschau nennt Ctrl+R, R in Visual Studio. Das gilt jetzt auch im Designer (erste Stufe: nur Hinweis).
- **Typwechsel ersetzt den C#-Typ**, wenn weder Konverter noch Enum-Mapping ihn bestimmen (Typ wie `EntityCode.PropertyFor`, Initialisierer und nicht mehr passende Längen-/Stellen-Angaben fallen weg; ein Speichertyp – `HasColumnType`, `[Column(TypeName)]` – bekommt bei gleichem Grundtyp die neuen Zahlen, bei anderem einen Hinweis). Bleibt der C#-Typ gleich (`VARCHAR2` → `NVARCHAR2`), gilt der Weg einer Facetten-Änderung. Mit Konverter, Enum oder Schatten-Property nur ein Hinweis. Verwendungen, die nicht mehr passen, meldet der Build des Nutzers.
- **Mehrere Entities auf einer Tabelle:** geschrieben wird nur in die führende (`EntityOf`), die anderen nennt die Vorschau.
- Vorschlag (nicht bestätigt): Typ-Hinweise, die keine Fehler sind (Zeitzone, RAW-Länge), ergeben keine Zeile; Facetten-Zeilen nur, wenn sich im Code eine Zahl ändern würde.
- Vorschlag (nicht bestätigt, Code-Review): Auf einer View zählt NULL nicht (Oracle meldet Outer-Join-Spalten als nullable), und eine View, deren Entity auch eine Tabelle hat, bekommt keine Zeilen – was für die View geschrieben würde, verschöbe auch die Tabelle. Leiste, Meldungs-Links, Bericht und der Abschnitt „C#“ des Designers nur mit verknüpftem Projekt (`ClrModelState.Link`); mit Modelldatei nennt die Meldung die Tabellen ohne Links.

## Nachtrag R22 (2026-12-25): Vorschlag, nicht bestätigt

Aus dem Tiefen-Review 3.84.0 und seinem Code-Review (Protokoll `docs/work-packages/r22-review-code-write.md`), ohne den Nutzer entschieden:

- **Zurücksetzen nach einem Fehler.** Scheitert eine Datei, obwohl die Prüfung vorher alle für schreibbar hielt, bekommen die schon geschriebenen ihren alten Inhalt zurück, neue werden gelöscht – nur solange sie noch genau das Geschriebene enthalten. Was sich nicht zurücksetzen lässt, steht mit Grund in der Liste. Grund: Eine halb geschriebene Änderung ergänzte der zweite Lauf nicht. Alternative: stehen lassen und nennen.
- **Welche Konfiguration geändert wird.** Nur die des verknüpften Kontexts (`ConfigurationSites`), erkannt an Registrierung, Tabelle und Projekt; auch eine einzige Klasse wird geprüft. Alles andere wird mit Datei und Zeile genannt. Der Core liest nur Syntax: Wo das nicht reicht, nennt er lieber, als zu raten. Alternative: die ganze Änderung sperren.
- **Zweite Prüfung vor dem Schreiben.** Beim Klick auf „Ins Projekt schreiben“ werden Branch und „nicht der verknüpfte Klon“ noch einmal geprüft. Hat sich etwas geändert, wird nichts geschrieben, sondern neu geplant; erst der nächste Klick schreibt. Alternative: eine Rückfrage im Dialog.
