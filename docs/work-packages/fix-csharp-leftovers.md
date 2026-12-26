# Fixes: Reste zum C#-Modell und zum Schreiben ins Projekt

Branch `fix/csharp-leftovers`, 2026-12-26. Teil des zweiten Nachtlaufs (Auftrag: `fix-foreign-changes-overwritten.md`). Die Punkte stammen aus den „Resten aus Reviews“ in `docs/backlog/clr-model.md` (R21, R22) und `compare-designer-audit.md`, dazu sechs Befunde aus dem Review seit 3.84.0.

## Behoben
**„Als C#“ und Modell-Export**
- **Join-Tabelle ohne Klasse:** `new Dictionary<string, object> { ["ArtikelId"] = 1 }` statt `new ArtikelTag { … }`. Zahlen tragen den Typ der Property (`(long)1`), wie im anonymen `HasData`. Eine generische Entity bekommt ihr Typargument (`new Entry<int>`).
- **Abstrakte Klasse:** „Als C#“ und `HasData` sind gesperrt, der Grund steht am Eintrag.
- **Export:** `EntityExport.IsAbstract`, `SplitTableExport.IsView`, `PropertyExport.ConverterNeedsInstance`, verschachtelte Converter mit ihrer Klasse (GD14). Alles optional: `ModelExport.CurrentFormatVersion` 6 (jedes Projekt wird einmal neu gelesen), Modelldateien bleiben bei Version 1.
- **Aufgeteilte Entities:** Eine fehlende weitere View heißt im Bericht „View“.

**Ins Projekt**
- **GD9:** Designer und „Ins Projekt“ kennen die Fremdschlüssel einer neuen Spalte, vor dem Lauf aus dem Entwurf (`ColumnChanges.ForeignKeysOf`), danach aus dem Schema (`ProjectCodeChange.Outgoing`).
- **GD13:** Eine vorhandene Klasse bekommt das `using` für ein neues Enum, wenn der Klon genau einen Namespace dafür nennt. Sonst, und wenn die `using`-Zeilen in einem `#if` stehen, bleibt der Hinweis.
- **GW-14:** Beim Löschen einer Property nennt der Plan auch `[ForeignKey]` an Navigationen anderer Klassen, die zur Entity führen, und `[InverseProperty]` auf die Navigation über der Property.
- **`ConfigurationSites.MayServe`** folgt Aufrufen über mehrere Hilfsmethoden, auch ohne Punkt und im Kreis. Eine Klasse, die nur der Helfer eines anderen Kontexts registriert, gehört diesem.

**Bericht, LINQ, Diagramm, Designer**
- Abweichungen geerbter Properties stehen je Tabelle einmal da (`ClrModelMapping.InheritedHere`), auch in Statusleiste und Spalten-Ansicht.
- Beziehungsfilter: Hat nur ein abgeleiteter Typ die Navigation, sagt die Begründung das.
- „Kind einmal lesen“: Der Bereich heißt `row`, wenn die Wurzel `x` heißt.
- Designer: Eine FK-Spalte über den Schlüssel der Zieltabelle hinaus bekommt die gleichnamige Spalte, sonst keine; der Plan fragt danach.

## Aus dem Review seit 3.84.0 (R26)
- **A (M, Rückschritt aus R22, nicht ausgeliefert):** `ToTable("Auftrag")` galt gegen die Tabelle `AUFTRAG` als fremd, wenn eine Namenskonvention in `OnModelCreating` den Namen macht. Neue, geänderte und gelöschte Spalten erreichten die einzige Konfiguration nicht mehr. Namen passen jetzt auch über `UpperSnake` und ohne Groß/klein. Eine Klasse, die der verknüpfte Kontext sicher aus seiner Assembly nimmt und kein anderer haben kann, schließt der Name nicht mehr aus. Ein Test lässt den Plan über `samples/` laufen.
- **B:** Hinter einem optionalen Elternteil verlor LINQ bei NICHT, „hat keine“ und „≠“ Zeilen, deren Spalte NULL ist, wenn die Property nicht nullbar ist. Der Member wird jetzt selbst nach NULL gefragt. Gegen Oracle gemessen: ohne Fix fehlt die Zeile, mit Fix liefert EF Core 8 die Zeilen des Grids. Betraf auch „≠“ bei Datum und bool.
- **C:** In einem negierten `Any` sagt der Hinweis jetzt, dass Zeilen zu viel kommen, nicht dass welche fehlen.
- **D:** Eigene Typen ohne Enum (`KundenNr`) bekommen ihr `using` oder den Hinweis, in neuen und vorhandenen Klassen (`NewEntityCode.ProjectTypesOf`).
- **E (schon vor 3.84.0):** bestätigt – `BoolToStringConverter` hat keinen parameterlosen Konstruktor. Der Export prüft das für jeden Converter; solche und private bleiben von Hand. Für ältere Modelldateien kennt `PropertyCode` die beiden Converter von EF Core mit Pflichtargumenten.
- **F (schon vor 3.84.0):** bestätigt – der neue Spaltenname kommt in das vorhandene `[Column(TypeName = …)]`.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **Abstrakte Klasse:** sperren mit Grund. Alternative: die abgeleitete Klasse je Zeile aus dem Diskriminator wählen (Backlog, braucht seinen Wert im Export).
- **`[InverseProperty]`:** eigener Satz, weil die Navigation stehen bleibt. Alternative: nur nennen, was die Property selbst betrifft.
- **GD13:** Findet der Klon den Typ in zwei Namespaces, wird er nur genannt. Alternative: den Namespace der übrigen Entities bevorzugen.
- **A:** Können mehrere Kontexte dieselbe Klasse haben, entscheidet weiter der Tabellenname. Ein Präfix der Konvention (`T_AUFTRAG`) gilt dann als fremd und wird nur genannt. Alternative: trotzdem schreiben, mit Hinweis.
- **Designer:** gleichnamige Spalte, sonst leer. Alternative: die Spalten eines passenden Unique-Schlüssels vorschlagen.
- **Diagramm:** der Name `row`.

## Nicht gebaut, bleibt im Backlog
- **`OfType<Auto>()` für Filter auf Spalten einer abgeleiteten Klasse:** nicht beweisbar gleich. EF liest nur Zeilen mit dem Diskriminator von `Auto`, das Grid jede Zeile mit dem Wert. Sicher wäre es nur, wenn ein Filter den Diskriminator festlegt.
- **`using` für den Converter** einer neuen Property in einer vorhandenen Konfiguration (beim Beheben gefunden).

## Tests
- `CSharpRowsTests`, `ClrModelMappingTests`, `NewEntityCodeTests`, `EntityCodeChange*Tests`, `PropertyCodeTests`, `LinqFilterTests`, `LinqRelationFilterTests` (Core und Oracle), `QueryCodeTests`, `ModelHostTests` (Kontext `ParcelContext`), `ProjectCodeChange*Tests`, `TableDesignerDraftTests`.
- Nicht geprüft: die Oberfläche von Hand (gesperrter Menüeintrag, leere Zielspalte im Designer), ein echtes Projekt über EF Core 9 oder 10.
