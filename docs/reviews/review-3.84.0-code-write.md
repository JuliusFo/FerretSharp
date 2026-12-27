# Tiefen-Review C#-Code erzeugen und ins Projekt schreiben 3.84.0 (2026-12-25)

Teil eines Nachtlaufs. Der Nutzer hat am 2026-12-25 vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Der Ablauf wurde noch nie vollständig gelesen. Er reicht von jedem Befehl, der C# erzeugt (Zeilen als Objekte, Filter als LINQ, Abfrage aus dem Diagramm, Entity aus einer Tabelle), bis zum Text in Zwischenablage, Konsole oder Vorschau, und von einer Änderung oder Abweichung über Plan und Diff bis zu den Dateien im Arbeits-Klon.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Der Nutzer hat sie vor dem Lauf nicht gesehen; sie stehen in `.claude/skills/deep-review/flows.md` (`code-write`).

Zuerst entstand eine **Landkarte** (Anhang): zehn Eintrittspunkte, rund 8.300 Zeilen. Dann lasen drei Agenten nach Blickwinkel, nur lesend:
- **GD** – Daten und Bedeutung (Invarianten 1 und 5)
- **GW** – Schreiben ins Projekt, Zustand und Wettläufe (3 und 4)
- **GG** – Sicherheit (2, dazu die Pfade aus 3)

Tests bewertet die Mutations-Stichprobe unten. Gelesen wurde `3bd7d945`, umgesetzt ab `9f342cf5` (3.84.0 plus Unreleased).

**Belege:**
- **Nachgestellt** = ein Test zeigte das falsche Verhalten am alten Code.
- **Gemessen** = mit EF Core 8.0.34 und dem Oracle-Provider 8.23 gegen Oracle Free 23, bei Git am laufenden Prozess.
- **Test** = ein neuer Test deckt den Fall ab; ob er am alten Code rot war, ist nicht festgehalten.
- **Am Code** = im Code bestätigt; der Test entstand erst mit dem Fix.

**Ergebnis:** 1× S, 17× M, 27× K, dazu zwei Verdachtsfälle, von denen sich einer bestätigte. Umgesetzt als R22 (Branch `wp/r22-review-code-write`, Protokoll `docs/work-packages/r22-review-code-write.md`, Release 3.85.0). Von einigen Befunden bleibt ein Rest, siehe „Verworfen und nicht behoben“.

> **Zu GD1 selbst nachsehen:** Früher erzeugte Konfigurationen können den Fehler enthalten. Im eigenen Projekt nach `HasDefaultValueSql` auf Pflicht-Spalten mit `bool`, Zahl, Enum oder `TimeSpan` suchen. Nur bei einem festen Default (`5`, `'J'`) entfernen: Bei einer Sequence (`….NEXTVAL`) oder einem anderen Ausdruck muss die Zeile bleiben, sonst speichert EF Core `0` (Code-Review R22, Befund 1).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R22 |
|---|---|---|
| 1 | Erzeugter Code kompiliert im Projekt des Nutzers (oder sagt, was fehlt) und meint genau, was Grid, Filter oder Diagramm zeigten; was nicht geht, bleibt sichtbar weg | Lücke: **GD1**, GD2–GD12, GD-V1; Rand GD13–GD15, GD18–GD21, GG4 |
| 2 | Kein Text aus Datenbank, Filter, Namen oder Modelldatei wird zu Code | hält: kein Weg gefunden. Rand: GG2 (unsichtbare Zeichen roh im Literal) |
| 3 | Geschrieben werden nur Dateien und Zeilen der Vorschau, nur im gewählten Arbeits-Klon, nur solange sie unverändert sind; ganz oder gar nicht | Dateien, Zeilen, Kodierung und Zeilenenden halten; kein Weg aus dem Klon heraus. Lücke: GW-3 (ganz oder gar nicht), GW-4; Rand GW-9, GG3, GG5–GG7 |
| 4 | Was das Werkzeug nicht versteht, wird abgelehnt oder genannt, nie überschrieben oder verdoppelt | Lücke: GW-1, GW-2, GW-5, GW-6; Rand GW-7, GW-8, GW-10–GW-16, GG1 |
| 5 | Eine Abweichung wird nur gemeldet, wo Modell und Datenbank sich wirklich unterscheiden, und die angebotene Änderung behebt sie | hält im Kern. Lücke: GD11; Rand GD16, GD17 |

Vier Ursachen tragen die meisten Befunde:
- **Der erzeugte Code nahm an, dass Modell und Datenbank dasselbe sagen:** bei NULL, Typ, Constraint, Default und Schema (GD1, GD3, GD5, GD9, GD10).
- **Was sich nicht ausdrücken ließ, fiel ohne ein Wort weg** (GD6, GD12, GD13, GD15, GD20).
- **Stellen im Projekt wurden nach Zeile oder Namensende gefunden, nicht nach Bedeutung** (GW-1, GW-2, GW-5, GW-6, GW-10, GW-11).
- **Geprüft wurde beim Planen, nicht noch einmal beim Schreiben** (GW-3, GW-4, GW-9).

## Befunde

Orte ab `src/`: `CG` = `FerretSharp.Core/ClrModel/CodeGen`, `CE` = `FerretSharp.Core/ClrModel/CodeEdit`, `UI` = `FerretSharp.UI`. Die Zeilen in den Berichten galten dem gelesenen Stand und sind hier weggelassen.

### Schwer

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| GD1 | `CG/PropertyCode` | **`HasDefaultValueSql` auf einer Pflicht-Spalte: Aus `false` oder `0` wird beim Speichern der Default der Datenbank.** Bei `AKTIV CHAR(1) DEFAULT 'J' NOT NULL` lässt EF Core die Spalte im INSERT weg, sobald die Property ihren C#-Default hat; gespeichert wird `J`, also `true`. Ebenso Zahlen, Enums und `TimeSpan`. Die App des Nutzers schreibt damit still falsche Daten.<br>→ Die Zeile entfällt bei NOT NULL und `bool`, Zahl, Enum oder `TimeSpan`, wenn der Default ein Literal ist; ein Hinweis nennt ihn. Sequence und andere Ausdrücke behalten sie (Code-Review R22). Kein Hinweis, wenn beide Defaults gleich sind (`'N'`, `0`). `DateTime`, Text, `Guid` und nullbare Typen bleiben. | nachgestellt, gemessen | behoben; **früher erzeugten Code prüfen** |

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| GD2 | `CG/LinqFilter` | **Ein Filter auf eine Kombination von Flags kompiliert nicht:** `x.Merkmale == A \| B`, `==` bindet stärker.<br>→ Der Wert steht in Klammern. | nachgestellt | behoben |
| GD3 | `CG/QueryCode` | **Abfrage aus dem Diagramm: Zeilen ohne Elternteil fehlen, ohne Hinweis.** EF verbindet eine Pflicht-Navigation mit `INNER JOIN`, das SQL ohne garantierten Constraint mit `LEFT JOIN`.<br>→ Ein Hinweis nennt Navigation und Folge. | nachgestellt, gemessen | behoben (Hinweis) |
| GD4 | `CG/LinqFilter` | **Bedingungen über einen optionalen Elternteil fanden andere Zeilen als das SQL:** „≠“ auf einen Tag oder Ja/Nein verlor die Zeile ohne Elternteil, „= Nein“ und „≤ 31.12.9999“ fanden sie. Ob `!x` sie mitnimmt, hängt am Converter.<br>→ „Kann NULL sein“ gilt auch wegen des Wegs; `bool` immer mit `==` oder `!=`. | nachgestellt, gemessen | behoben |
| GD5 | `CG/LinqFilter`, `CG/CSharpRows` | **Spalte erlaubt NULL, Property nicht:** EF macht aus `== null` ein `0 = 1`, „≠“ und NICHT-Gruppen verlieren die Zeilen mit NULL. Als Objekt oder `HasData` stand dort `0` oder `""`.<br>→ „ist (nicht) NULL“ bleibt als Kommentar draußen, „≠“ und NICHT-Gruppen bekommen Kommentar und Warnung, ein NULL in der Zeile einen Kommentar. | nachgestellt, gemessen | behoben |
| GD6 | `CG/QueryCode` | **Reihenfolge des gewählten Kinds:** Eine Sortierspalte ohne Property fiel weg, der Code nahm womöglich ein anderes Kind als SQL und Vorschau.<br>→ Hinweis. | nachgestellt | behoben |
| GD7 | `CG/CSharpRows` | **`HasData` mit Schatten-Properties:** `new { Id = 4711 }` ist ein `int`, EF lehnt ihn für `long`, `byte` oder `double` beim Modellbau ab.<br>→ Cast auf den Typ der Property. | nachgestellt, gemessen | behoben |
| GD8 | `CG/PropertyCode` | **`HasConversion<string>()` ging verloren**, wenn eine neue Property einer vorhandenen nachgebildet wurde; EF liest das Enum dann als Zahl aus einer Textspalte und scheitert.<br>→ Der gespeicherte Typ zählt mit, die Zeile wird geschrieben. | nachgestellt, gemessen | behoben |
| GD9 | `CG/EntityCode` | **Eine FK-Property bekam einen anderen Typ als der Schlüssel, auf den sie zeigt** (`long` gegen `int` bei `NUMBER(10)`). EF baut dann das ganze Modell nicht.<br>→ Sie bekommt den Typ des Schlüssels; geht das nicht, keine Navigation und ein Hinweis. Gilt auch für kopierte Properties und Navigationen. | nachgestellt (kopierte: am Code), gemessen | behoben, **Rest offen** |
| GD10 | `CG/EntityCode` | **Entity für eine Tabelle eines anderen Schemas ohne Schema:** ORA-00942 oder eine gleichnamige falsche Tabelle.<br>→ `ToTable(name, schema)` bzw. `ToView`; ein Synonym steht unter seinem eigenen Namen. | nachgestellt | behoben |
| GD11 | `ClrModelMapping` | **Bei Vererbung in einer Tabelle führte die alphabetisch erste Entity,** auch eine abgeleitete: Filter als LINQ fanden nur deren Zeilen.<br>→ Derselbe Befund wie MD1 im Review `clr-model`. | nachgestellt | behoben in R21 (`ClrModelMapping.Rank`) |
| GD12 | `CG/CSharpCode` | **Zahlen mit mehr als 28 Stellen wurden still gerundet.**<br>→ Kommentar mit dem Wert; `double` und `float` runden weiter. | nachgestellt | behoben |
| GW-1 | `CE/CodeChangePlan`, `CE/EntityCodeChanges` | **Zwei benachbarte Spalten löschen, oder die letzte löschen und eine anlegen, sperrte die ganze Änderung** („betreffen dieselbe Stelle“): Beide nahmen dieselbe Leerzeile mit.<br>→ Benachbarte Löschungen werden ein Block, eine neue Zeile nimmt den Platz der gelöschten ein. | nachgestellt | behoben |
| GW-2 | `CE/EntityCodeChanges`, `CE/NewEntityCode` | **Eine neue Zeile landete außerhalb ihres Blocks, wenn die Klammer auf derselben Zeile schließt:** hinter `});` eines einzeiligen Lambdas, und das war schreibbar. Ebenso in einem mehrzeiligen Kommentar dahinter; von zwei `DbSet` in einer Zeile wurde das erste mitkopiert.<br>→ Eingefügt wird hinter dem Knoten, nicht hinter der Zeile. **Dabei gefunden:** Bei einer Klasse ohne Rumpf (`class Kunde : Basis;`) landete die Property oben in der Datei und war schreibbar; jetzt ein Problem mit Grund. | nachgestellt | behoben |
| GW-3 | `CE/CodeChangeWriter`, `CE/EntityCodeChanges` | **Scheiterte eine Datei mitten im Schreiben, blieben die anderen geschrieben,** und ein zweiter Versuch holte die fehlende Konfigurationszeile nicht nach.<br>→ Geschriebenes wird zurückgesetzt, wenn es noch genau das Geschriebene ist, sonst mit Grund genannt. Jede Datei wird direkt vor ihrem Schreiben noch einmal geprüft. Fehlt nur die Konfigurationszeile einer Property, die genau so dasteht wie erzeugt, wird sie nachgeholt. | nachgestellt (Nachholen: Test) | behoben |
| GW-4 | `UI/…/ProjectCodeChangeView` | **Wechselte das Modell, während geplant wurde, blieb der alte Plan stehen und schreibbar.**<br>→ Nach dem Planen Vergleich mit dem aktuellen Modell, sonst neu; bis dahin ist der Knopf gesperrt. | nachgestellt | behoben |
| GW-5 | `CE/EntityCodeChanges` | **Bildete der Arbeits-Klon die Spalte schon unter anderem Namen ab, kam eine zweite Property dazu.**<br>→ Der geschriebene Spaltenname zählt (`HasColumnName`, `[Column]`), ein Hinweis nennt die vorhandene. **Dabei gefunden:** Eine neue Spalte mit dem alten Namen einer umbenannten bekam still keine Property; behoben. | Test | behoben |
| GW-6 | `CE/EntityCodeChanges`, `CE/CodeScan` | **Mehrere Konfigurationen derselben Entity:** Die neue Zeile ging in die alphabetisch erste, Längen änderten sich in allen, auch in der eines anderen Kontexts.<br>→ `ConfigurationSites` wählt: vom verknüpften Kontext registriert, dann passende Tabelle, dann Projekt des Kontexts. Nicht Unterscheidbares wird mit Datei und Zeile genannt, nicht geändert. | Test | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| GD13 | Einer neuen Entity fehlte das `using` für Enums. → `using` oder Hinweis; in einer vorhandenen Klasse nur ein Hinweis. | nachgestellt (vorhandene Klasse: am Code) | behoben, **Rest offen** |
| GD14 | Enums innerhalb einer Klasse wurden ohne sie geschrieben (`Art` statt `Kunde.Art`). → Der Export nennt die Klasse. | nachgestellt | behoben, **Rest offen** (Converter) |
| GD15 | `DateOnly` verlor die Uhrzeit ohne Hinweis. → Kommentar mit dem Wert. | nachgestellt | teilweise, siehe unten |
| GD16 | Eine Zeile „Länge zu kurz“ nahm auch das `?` mit, ein NULL-Wechsel änderte auch die Länge. → Nur die gemeldeten Arten. | Test | behoben |
| GD17 | `INTERVAL YEAR TO MONTH`, `BOOLEAN` und `TIMESTAMP WITH LOCAL TIME ZONE` ergaben eine Abweichung, die sich nicht beheben ließ. → Erzeugen und Prüfen nutzen dieselbe Zuordnung. | Zuordnung am Provider gemessen, Lesen einer Zeile nicht | behoben |
| GD18 | Diagramm: Parameter und Lambda mit gleichem Namen (CS0136), Schlüsselwörter ohne `@`. → Namen reserviert, `@` gesetzt. | nachgestellt | behoben |
| GD19 | Fehlende `required`-Member ergaben CS9035. → Der Export kennt sie; NULL wird geschrieben, alles andere genannt, auch Navigationen. | am Code | behoben |
| GD20 | FK auf eine Spalte ohne Property: `HasPrincipalKey` fehlte, EF verband mit dem Primärschlüssel. → Keine Navigation und ein Hinweis. | nachgestellt | behoben |
| GD21 | U+2028 und U+2029 standen roh im `char`-Literal. → Mit GG2 behoben. | nachgestellt | behoben |
| GW-7 | Nicht lesbare oder gesperrte Dateien fehlten in der Meldung „Klasse nicht gefunden“. → Sie werden genannt. | am Code | behoben |
| GW-8 | `A` → `B`, neue Spalte `A`, dann `A` → `X`: Die zweite Umbenennung überschrieb die erste. → Jede Spalte behält ihre eigene. | nachgestellt | behoben |
| GW-9 | Branch und „verknüpfter Klon“ wurden beim Schreiben nicht noch einmal geprüft. → Bei Abweichung wird nichts geschrieben, sondern die neue Vorschau gezeigt. | Test | behoben |
| GW-10 | Halb qualifizierte Namen (`Entities.Kunde`) passten auf jeden Namespace mit diesem Ende. → Aufgelöst über die umschließenden Namespaces; `global::` wird verstanden. | nachgestellt | behoben |
| GW-11 | Eine alte `partial`-Kopie in einem anderen Projekt oder einem Klon unterhalb des Arbeits-Klons wurde mitgeändert. → Eigene Klone werden nicht gelesen (Submodule schon), Teile aus verschiedenen Projekten sind ein Problem. | am Code | behoben |
| GW-12 | Konfiguration in anderer Form (Lambda ohne Block, Basisklasse, Extension-Methode, `var e = …`, in einem `if`) hieß „konfiguriert keine Länge“, beim Umbenennen kam ein zweites `HasColumnName` dazu. → Mit Datei, Zeile und Code genannt, nichts doppelt; `Property((x) => x.A)` wird geändert. | nachgestellt | behoben (genannt, nicht geändert) |
| GW-13 | NULL-Wechsel einer geerbten Property ohne Hinweis; nach dem Löschen eine falsche Meldung. → Eigener Hinweis, neuer Text. | Test | behoben |
| GW-14 | Attribute mit Text (`[Index("Name")]`) und berechnete Member nannten eine gelöschte Property weiter. → Sie werden genannt. | Test | behoben, **Rest offen** |
| GW-15 | Dasselbe `using` wurde zweimal eingefügt (CS0105). → Einmal. | nachgestellt | behoben |
| GW-16 | Code hinter `#if` war unsichtbar. → Ein Hinweis, wenn er den Namen enthält. | Test | behoben (Hinweis) |
| GW-17 | Datei in Visual Studio mit ungespeicherten Änderungen offen: von außen nicht zu erkennen. → Ein Satz im Tooltip. | nicht nachgestellt | nur Hinweis |
| GG1 | Schlüsselwörter als Namen (`@event`): Property doppelt geschrieben, Umbenennen ergab einen Syntaxfehler. → Verglichen wird ohne `@`, geschrieben über `CSharpCode.Identifier`. | nachgestellt | behoben, **Rest offen** |
| GG2 | Zeichen, die die Schreibrichtung ändern oder unsichtbar sind, und halbe Surrogate standen roh im Literal; die Vorschau zeigte etwas anderes, als geschrieben wurde. → `\uXXXX`, im Kommentar `·`; der Joiner in Emojis bleibt. | nachgestellt (halbe Surrogate: am Code) | behoben |
| GG3 | Name einer neuen Entity mit unsichtbarem Zeichen oder Gerätename (`Aux`). → Nur Buchstaben, Ziffern und `_`; Gerätenamen abgelehnt. | nachgestellt | behoben |
| GG4 | Zeilenvorlage: `{Property}` in einem Filterwert wurde ersetzt. → In einem Durchgang. | nachgestellt | behoben |
| GG5 | „Nie der verknüpfte Klon“ verglich nur Pfadtexte; über eine Junction ging es doch. → `UserFolderPaths.SameFolder`. | Test | behoben, **Rest offen** |
| GG6 | `git status` folgte einer `.git`-Datei auf eine fremde Freigabe. → git wird dann nicht gestartet, auch nicht bei so einem `commondir`. | Test (kein Start); der Zugriff durch git ist nicht gemessen | behoben |
| GG7 | Projektdateien wurden durch Links gelesen. → Ein Link zählt als nicht lesbar. | Test, unter Linux gelaufen (unter Windows übersprungen, braucht Rechte für Symlinks) | behoben |

### Verdacht aus dem Review, gemessen

| # | Verdacht | Ergebnis |
|---|---|---|
| GD-V1 | Eine Bedingung auf einer CHAR-Spalte findet „als Parameter“ nichts | **Bestätigt, nachgestellt und behoben.** EF bindet den Text als `NVARCHAR2`, Oracle vergleicht dann ohne Auffüllen; Literal und Liste finden die Zeile. Jetzt steht `TrimEnd()` auf beiden Seiten. Ein Enum, das kürzer als die Spalte ist, und ein Wert nur aus Leerzeichen gehen nicht als Parameter; der Grund steht da. |
| GD-V2 | „In Liste“ mit über 1.000 Werten scheitert | **Widerlegt.** Der Provider teilt 1.001 Werte in zwei Listen, die Abfrage läuft. |

**Zeilen ohne eigene Nummer, behoben:**
- Nach einem Typwechsel zu einem Typ, der NULL erlaubt, blieben `[Required]` und `IsRequired()` stehen (GD; Test). Mehrere Attribute einer Liste gehen jetzt gemeinsam.
- Nach dem Zeitlimit lief git weiter: `cmd\git.exe` ist nur ein Starter (GG; gemessen). Beendet wird jetzt der ganze Baum.

## Verworfen und nicht behoben

**Verworfen:**
- **GD-V2** (oben).
- **GD15, zweiter Teil** („ganzer Tag“ auch für `DateOnly`): Der Provider bildet `DateOnly` nicht auf `DATE` ab; ohne Angabe wird daraus `NVARCHAR2(10)`, die Abfrage endet in ORA-01861 (gemessen).
- **GW-2, einzeilige Klasse:** Sie wurde nicht falsch geschrieben, sondern mit einem unverständlichen Syntaxfehler abgelehnt. Jetzt geht es.

**Offen, im Backlog:**
- **GD9:** Der Designer und „Ins Projekt“ für eine neue Spalte kennen den Fremdschlüssel nicht und schreiben für `NUMBER(10)` weiter `long`.
- **GD13:** In eine vorhandene Klasse kommt kein `using`, nur ein Hinweis.
- **GD14:** Verschachtelte Converter (`Kunde.JaNein`) stehen weiter ohne ihre Klasse im Export.
- **GW-12:** Die genannten Formen werden nicht geändert.
- **GW-14:** Attribute an anderen Entities (`[ForeignKey("KundeId")]`, `[InverseProperty]`) werden nicht genannt.
- **GG5:** `subst`-Laufwerke und Netzlaufwerk gegen UNC werden nicht als derselbe Ordner erkannt.

**Offen, ohne Backlog-Eintrag:**
- **GG1:** Klassen, die selbst wie ein Schlüsselwort heißen (`new event`); kein praktischer Fall.
- **Nullbare Spalte mit Default:** `HasDefaultValueSql` bleibt; ein bewusst gesetztes `null` wird zum Default (gemessen).
- **`filter.<x>.clean`** in der `.git/config` eines Arbeits-Klons kann bei `git status` ein Programm starten. Die Frage dazu steht im Protokoll.

## Ohne Befund geprüft (Auszug)

- **Einschleusen:** Literale, Kommentare, Bezeichner, Typ und `using` des Kontexts, Argumente von git, HTML und Zwischenablage. Verbatim-, Raw- und interpolierte Strings werden nie erzeugt.
- **Verlassen des Klons:** `..`, absolute Pfade, Links auf dem Weg, alternative Datenströme, temporäre Datei. Eine neue Datei überschreibt nie eine vorhandene.
- **Dateien:** UTF-8 und UTF-16 mit und ohne BOM, gemischte Zeilenenden, fehlender letzter Umbruch; ANSI und Binärdateien werden abgelehnt. Schreibschutz und Sperren fallen vor dem ersten Schreiben auf.
- **Filter:** Datum ohne Uhrzeit mit allen Operatoren, Textsuche mit `%` und `_`, ODER- und NICHT-Gruppen, Beziehungsfilter mit mehrspaltigen Schlüsseln.
- **Drift:** Paare zum Umbenennen, Views, Converter nur als Hinweis, Tausch von Namen im Designer.
- **Log und Verlauf:** Der Schreibweg loggt keine Werte.
- **Ausnahmen-Datei des Berichts:** vor jeder Änderung neu gelesen, eine ungültige oder neuere nie überschrieben.

## Mutations-Stichprobe

Ein eigener Agent hat 90 Brüche in einem Build einzeln eingeschaltet (Stand nach den Korrekturen des ersten Code-Reviews). **37 fing kein Test**, davon jetzt 30 mit neuen oder erweiterten Tests. Die übrigen sieben sind gleichwertig, zweite Sperren hinter einer ersten oder schon durch einen Integrationstest gehalten. Ein Fehler im Produktcode war nicht darunter.

Die Überlebenden:

| Mutation | Ort | Jetzt gefangen von |
|---|---|---|
| Einfügen an der Stelle einer Entfernung erst danach | `CodeChangePlan` | `A_column_name_takes_the_place_of_an_attribute_that_goes` |
| nicht zurückgesetzte Datei (Fehler beim Zurücksetzen) nicht gemeldet | `CodeChangeWriter` | `A_file_that_fails_after_others_were_written_puts_those_back` (Fall "gone") |
| uncommittete Datei nicht erkannt, wenn der Clone-Ordner unter der Git-Wurzel liegt | `CodeTarget` | kein Test: Work-Klon ist immer die Git-Wurzel (WorkCloneChoices.RootOf); der Zweig greift nicht |
| neue Zeile nicht mehr zuerst in die Konfigurationsklasse | `ConfigurationSites` | `A_new_column_goes_into_the_part_with_the_properties_and_the_configuration_class` |
| Konfiguration einer View zählt als fremde | `ConfigurationSites` | `The_configuration_of_a_view_is_the_entitys` |
| neue Property in die erste partial-Datei statt in die mit den Properties | `EntityCodeChanges` | `A_new_column_goes_into_the_part_with_the_properties_and_the_configuration_class` |
| Typ einer Property mit Converter wird ersetzt | `EntityCodeChanges` | kein Test: allein gleichbedeutend: ProviderClrType und Values sperren auch; alle drei weg = E22, gefangen |
| Enum-Typ wird durch int/string ersetzt | `EntityCodeChanges` | kein Test: allein gleichbedeutend, wie E5 |
| IsRequired(false) bleibt bei NOT NULL, [Required] geht auch bei NOT NULL | `EntityCodeChanges` | `A_string_that_becomes_not_null_`… (erweitert) |
| neue Nachkommastellen fehlen im HasColumnType | `EntityCodeChanges` | `A_store_type_keeps_its_spelling_`… (Fall) |
| negative Skala wird nicht ersetzt | `EntityCodeChanges` | `The_precision_of_an_attribute_follows_the_column` (Fall) |
| entfernte Schlüsselspalte ohne Hinweis | `EntityCodeChanges` | `A_dropped_key_names_the_key_its_navigation_and_another_entity_on_the_table` |
| Navigation der entfernten FK-Property ohne Hinweis | `EntityCodeChanges` | `A_dropped_key_names_the_key_its_navigation_and_another_entity_on_the_table` |
| zweite Entity auf derselben Tabelle nicht genannt | `EntityCodeChanges` | `A_dropped_key_names_the_key_its_navigation_and_another_entity_on_the_table` |
| using trotz global using | `NewEntityCode` | `What_the_project_uses_globally_gets_no_using` |
| Registrierung mit festem Namen modelBuilder | `NewEntityCode` | `The_context_gets_a_using_for_another_namespace_`… (erweitert) |
| using-Alias zählt als using des Namespace | `CodeScan` | `The_context_gets_a_using_for_another_namespace_`… (erweitert) |
| GlobalUsings.cs wird nicht gelesen | `CodeScan` | `What_the_project_uses_globally_gets_no_using` |
| zweite Spalte eines Verbund-FK nimmt den Typ der ersten Schlüsselspalte | `EntityCode` | `A_foreign_key_to_a_unique_key_of_two_columns_names_it_and_takes_the_type_of_each` |
| HasPrincipalKey fehlt bei FK auf Unique-Spalte | `EntityCode` | `A_foreign_key_to_a_unique_key_of_two_columns_names_it_and_takes_the_type_of_each` |
| FK-Property ohne Converter des Schlüssels | `PropertyCode` | `A_foreign_key_property_takes_the_converter_of_the_key` |
| negatives Intervall positiv | `CSharpCode` | `Dates_use_constructors_only_as_precise_as_needed` (erweitert) |
| Wert der Property einer anderen Entity gesetzt | `CSharpRows` | `A_value_of_another_entity_on_the_table_is_a_comment` |
| Gruppe ohne Klammern bei „(a) && (b)“ | `LinqFilter` | kein Test: keine Bedingung hat heute die Form „(a) && (b)“ |
| Set<Dictionary> ohne Namen | `LinqFilter` | kein Test: hält ModelHostTests (Integration, Z. 151) – nur gelesen |
| 1:1-Navigation als Any() | `LinqFilter.Relations` | `A_one_to_one_child_is_asked_as_a_reference` |
| Navigation des falschen FK (Rechnungs- statt Lieferadresse) | `LinqFilter.Relations` | `Of_two_navigations_to_an_entity_the_one_over_the_columns_of_the_relationship_is_taken` |
| zweite Sortierung aufsteigend statt absteigend | `QueryCode` | `An_order_the_c_sharp_code_cannot_have_is_named` (erweitert) |
| Verbundschlüssel nur über die erste Spalte verbunden | `QueryCode` | `A_step_through_the_context_compares_every_column_of_the_relationship` |
| abgebrochenes Schreiben bleibt auf „Schreiben“ hängen | `ProjectCodeChange` | kein Test: das Token endet nur mit der Ansicht (Dispose), niemand sieht den Zustand |
| alter Plan wird in der Wartezeit geschrieben (Schutz im Klick) | `ProjectCodeChangeView.razor` | kein Test: zweite Sperre hinter dem gesperrten Knopf; beide weg = U10 |
| abgelehnte Dateien gelten als geschrieben (Änderung verschwindet) | `ProjectCodeChangeView.razor` | `Only_a_change_written_whole_counts_as_written_and_its_results_stay` |
| gewählter Ordner der Entity ignoriert | `ProjectCodeChangeView.razor` | `A_new_entity_goes_to_the_folder_chosen` |
| Plan während des Schreibens geht verloren | `ProjectCodeChangeView.razor` | `Another_request_locks_the_old_plan_and_is_planned_after_a_write` (writing: true) |
| Ergebnis verschwindet beim Neuladen des Modells | `ProjectCodeChangeView.razor` | `Only_a_change_written_whole_counts_as_written_and_its_results_stay` |
| inzwischen verknüpfter Clone wird beschrieben | `ProjectCodeChangeView.razor` | `A_work_clone_a_connection_links_meanwhile_is_not_written` |
| alter Plan in der Wartezeit schreibbar (Knopf und Klick) | `ProjectCodeChangeView.razor` | `Another_request_locks_the_old_plan_and_is_planned_after_a_write` (writing: false) |

## Anhang – Landkarte (Stand `3bd7d945`)

### Kette
- **Erzeugt:** Befehl → `CSharpRows`, `LinqFilter`, `QueryCodeBuilder`, `EntityCode` oder `PropertyCode` → `CSharpCode` (Literale, Bezeichner, Kommentare) → Zwischenablage, LINQ-Tab, Vorschau.
- **Geschrieben:** `CodeChangeRequest` (`ForTable`, `ForDrift`, `ForNewEntity`) → `ProjectCodeChange` (Arbeits-Klon, `IsLinkedClone`) → `CodeScan.Read` → `EntityCodeChanges.Plan` oder `NewEntityCode.Plan` → `CodeChangePlan` (`FileEdits`, Hashes) → `CodeTarget.CheckAsync` (git) → Vorschau (`LineDiff`) → `CodeChangeWriter.WriteAsync`.

### Eintrittspunkte
1. Zellmenü „Kopieren als“: C#-Wert, Objekte, `HasData`
2. LINQ aus Filtern: `LinqMenu`, Objekt- und Tab-Menü, Beziehungsfilter, „In LINQ-Konsole öffnen“
3. Beziehungsdiagramm: Abfrage, Stile, Kopieren, Konsole
4. Spaltenansicht: Property-Vorschlag, „Entity aus Tabelle“, Kopieren, „Ins Projekt …“
5. Designer: neue Spalten als Properties, nach dem Lauf „Ins Projekt …“
6. Leiste „C#-Modell weicht ab“ und `NewModelDrift` nach dem Neuladen des Schemas
7. Berichtsseite: Property oder Navigation kopieren, Ausnahmen, „Ins Projekt …“
8. Seit dem letzten Besuch
9. Agenten: Bericht (`AgentToolbox`)
10. Zweites Schreiben nach dem ersten, Build dazwischen, Arbeits-Klon gewechselt, Datei zwischen Vorschau und Schreiben geändert, zweites Fenster

**Von den Agenten ergänzt:**
- „In LINQ-Konsole öffnen“ im Objektmenü als eigener Weg (`ObjectMenuFacts.LinqOf`, `TableMenuBody`), „Kind einmal lesen“ im Diagramm
- Reiter „C#“ im Designer (nur Vorschau, `TableDesigner.PropertyLines`), Entity-Vorschau nach „Neue Tabelle“, Kopieren der Vorschläge (`PropertySuggestions`)
- `WorkCloneDialog` als Quelle des Ziels, Schreiben der Ausnahmen-Datei

### Dateien
- `FerretSharp.Core/ClrModel/CodeEdit/` und `CodeGen/`: alle Dateien
- `FerretSharp.Core/ClrModel/Report/`: `ModelReport`, `ModelReportIssues`, `ReportExceptions`, `ReportExceptionSource`
- `FerretSharp.UI/Components/`: `LinqMenu`, `ProjectCodeChangeView`, `QueryDesignPanel`
- `FerretSharp.UI/State/`: `ProjectCodeChange`, `ReportView`, `QueryDesignEditor`
- Nur die genannten Teile: `ColumnsView`, `TableDesigner`, `ReportPage`, `GridContextMenu`, `WorkspaceLifecycle.Schema`, `UserFolderPaths`, `ValueTable`, `TablePresentation`

### Nicht oder nur in Teilen gelesen
- Je Blickwinkel verteilt: GD las die Schreib-Klassen nicht, GW den Code-Generator nur auf Zustand und Schreiben hin, GG `ProjectStyle`, `ColumnChanges`, `ModelDrift` und `LineDiff` nur auf Text und Pfade hin.
- `QueryDesign`, `RelationLookup`, `SinceLastVisitService`, `AgentToolbox` bis auf den Bericht, `ScriptGuard`.
- ADRs außer 0040 und 0050 nur in Teilen; die Protokolle der beteiligten Pakete überwiegend per Suche; Tests nur in Auszügen, Integrationstests gar nicht.
