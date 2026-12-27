# Fixes: Reste zum C#-Modell und zum Schreiben ins Projekt → Release 3.85.0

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
- **`ConfigurationSites.MayServe`** folgt Aufrufen über mehrere Hilfsmethoden, auch ohne Punkt und im Kreis. In der App wirkt das erst seit dem Code-Review (Befund 1): Vorher wurden solche Hilfsklassen gar nicht gelesen. Eine Klasse, die nur der Helfer eines anderen Kontexts registriert, gehört diesem.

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
- **E (schon vor 3.84.0):** bestätigt – `BoolToStringConverter` hat keinen parameterlosen Konstruktor. Der Export prüft das für jeden Converter; solche und von außen nicht erreichbare bleiben von Hand. Für ältere Modelldateien kennt `PropertyCode` die beiden Converter von EF Core mit Pflichtargumenten.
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
- Pläne über einen Klon auf der Platte, wie die App ihn liest: `EntityCodeChangeCloneTests`.
- Nicht geprüft: die Oberfläche von Hand (gesperrter Menüeintrag, leere Zielspalte im Designer), ein echtes Projekt über EF Core 9 oder 10.

## E2E
Testinstanz mit eigener Datenbank und einem Arbeits-Klon der Beispiel-Solution (2026-12-26):
- „Ins Projekt“ auf `AUFTRAG` mit `ToTable("Auftrag")` schreibt Klasse und Konfiguration, das Ergebnis baut.
- Eine gesperrte Datei und ein nach der Vorschau gewechselter Branch werden mit Grund abgelehnt, nichts wird halb geschrieben.
- Gefunden: Die neue Property klebte an der darüber (Befund 11).

## Nachtrag: Code-Review (2026-12-26)
Eigener Reviewer-Agent über diesen Branch, mit Tests auf echten Dateien nachgestellt.

**Erster Durchgang** (`7c349ab5..6fcf2db8`): kein S, 4× M, 6× K, dazu 11 aus der App. Alle bestätigt und behoben, auch der Verdacht 9.
- **1 (M):** Der Scan liest nur Dateien mit einem seiner Wörter. Ein Helfer, der nur `modelBuilder.ApplyConfiguration(new KundeConfiguration())` enthält, fehlte, und die neue Zeile ging ohne Hinweis in die Klasse eines anderen Kontexts. `EntityCodeChanges.Words` kennt jetzt `ModelBuilder`. Die Tests davor übersahen es, weil `CodeScan.Of` jede Datei übergibt.
- **2 (M), Rückschritt dieses Branches:** `ApplyConfigurationsFromAssembly(assembly, predicate)` galt als sichere Quelle und schaltete den Vergleich des Tabellennamens ab. Jetzt eine eigene Stufe (`AssemblyUse.Filtered`): Der Tabellenname zählt weiter.
- **3 (M), Rückschritt dieses Branches:** Ein `global using` eines anderen Projekts galt für jede Datei, `using` und Hinweis fehlten (CS0246). Es zählt nur im eigenen Projekt (`CodeScan.GlobalUsings(path)`), auch für neue Entities; ist das Projekt unbekannt, wird das `using` geschrieben.
- **4 (M, vorher schon da):** `ShopModel.Configure(…)` und `ArchivModel.Configure(…)` galten als dieselbe Methode. Nennt der Aufruf einen Typ aus dem Klon, zählt er nur für diesen.
- **5 (K):** Eine Überladung, die nur die andere aufruft, galt als „nur vom anderen Kontext“. Das gilt jetzt nur, wenn ein anderer Kontext wirklich als Aufrufer vorkommt.
- **6 (K):** `x.Umsatz != null` auf einem nicht nullbaren Werttyp gibt CS0472, mit `TreatWarningsAsErrors` einen Fehler. Der erste Fix (`(decimal?)x.Umsatz != null`) half nicht: Die Messung des Reviewers lief mit unterdrückten Warnungen, siehe zweiter Durchgang, 1.
- **7 (K, vorher schon da):** Kannte nur eine Basisklasse oder eine andere Datei der Klasse das Enum, fehlte das `using`. Gefragt wird jetzt die Datei, in die die Property kommt.
- **8 (K, vorher schon da):** `[Column(name: "NAME")]` bekam beim Umbenennen den Namen ein zweites Mal.
- **9 (K, Verdacht, bestätigt):** Wird der eigene Schlüssel im selben Entwurf umbenannt, fand eine neue Spalte darauf dessen Typ nicht, vor und nach dem Lauf (`ColumnChanges.ByOldNames`).
- **10 (K, vorher schon da):** Auch `protected` Converter und öffentliche in einer privaten Klasse bleiben von Hand.
- **11 (K, in der App gesehen):** Eine neue Property bekommt eine Leerzeile, wenn die meisten Properties der Klasse eine zwischen sich haben, ebenso ein neues `DbSet`.

**Zweiter Durchgang** (`07eb94d9..6b90e921`): kein neues S oder M aus den Korrekturen, der Plan ist mit 425 Entities schneller als vorher (gemessen vor den letzten Korrekturen; was sie kosteten, steht bei der Gegenprüfung in `r28-review-saved-state.md`). 1× M (vorher schon da), 3× K, alle behoben. Diese letzten Korrekturen hat niemand mehr unabhängig geprüft.
- **1 (K), Befund 6 war nicht behoben:** Auch der Cast auf `decimal?` gibt CS0472/CS8073. Jetzt `(object)x.Umsatz != null`; vom Reviewer ohne `NoWarn` gemessen: keine Warnung, `IS NULL` bleibt in EF Core 8, 9 und 10. `HasValue` taugt nicht, EF Core 9 lässt die Prüfung dann weg. Ein Test übersetzt die erzeugten Ausdrücke mit Roslyn.
- **2 (M, vorher schon da):** Nehmen zwei Kontexte dieselbe Assembly mit Prädikat und nennt eine Klasse keine Tabelle, ging die Zeile ohne Hinweis in die Klasse des anderen. Sie wird jetzt nur genannt (`ConfigurationSites.MayBeEithers`).
- **3 (K, vorher schon da):** `using static`, ein Alias und `global::` werden aufgelöst.
- **4 (K), Rückschritt aus Befund 4:** Der eigene Aufruf zählt wieder, wenn die Methode in einer Basisklasse des genannten Typs steht oder eine Property oder ein Feld wie ein Typ heißt.

**Vorschlag, nicht bestätigt:**
- **Zweiter Durchgang, 2:** Auch die eigene Klasse wird nur genannt, wenn sie keine Tabelle nennt. Alternative: das Prädikat auswerten (`t.Namespace == "…"`).
- **3:** Eine Datei ohne eindeutiges Projekt bekommt das `using`, auch wenn es global schon da ist. Beim Zuordnen von Namen zählt ein `global using` dort weiter als möglich, sonst würde ihre Konfiguration nicht mehr gefunden.
- **11:** Es entscheidet die Mehrheit der Abstände. Alternative: der Abstand direkt darüber.
