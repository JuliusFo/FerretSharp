# R21 Fehler, Tests und Doku nach dem Tiefen-Review von C#-Modell und Verwendung im Code → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-clr-model.md`) in **einem** Paket. Vierter Teil des Nachtlaufs vom 2026-12-25 (Auftrag: `fix-flaky-tests.md`); der Nutzer hat vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Branch `wp/r21-review-clr-model`, setzt auf `fix/backlog-core` auf. Die Befunde wurden von drei Agenten in getrennten Arbeitsbäumen umgesetzt (Zuordnung, Zustand, Verwendung) und danach zusammengeführt.

## Zuordnung und Werte
**Mehrere Entities je Tabelle (MD1, MD10, MD11)**
- `ClrModelMapping.Rank` entscheidet, welche Entity für die Tabelle steht; `EntitiesOf` ist danach sortiert.
- `ModelExport` nennt, was EF ohne eigene Property abbildet: `OtherColumns` (Complex Types, JSON), `SplitTables`, dazu `SetType` und `IsSharedType` für Entities ohne eigene Klasse.
- Die Spalten-Ansicht zeigt für solche Spalten den Pfad (`Adresse.Strasse`) statt „–“; die Werte bleiben roh.

**Was es gibt, wie Oracle es auflöst (MD8, MD9, MD12, MD14, MG-7)**
- `SchemaCache.GetExistingAsync` schlägt Namen nach, die nicht in der Liste stehen. Das kostet je 500 Namen eine Abfrage, und nur, wenn Namen fehlen.
- Die Zuordnung ist linear und abbrechbar.

**Werte (MD7, MD15)**
- `ValueTable` trennt den Schlüssel (abgeschnitten) vom Wert (wie gespeichert). `ValuePicker` arbeitet mit einer Liste der gewählten Werte statt mit einem Text.

## Zustand, Watcher, Konsole
**Neuer Build und Modelldatei (MS1, MS2, MS7, MS17)**
- `BuildOutputWatcher.NeedsReplacing`; Ordner und Watcher werden vor `ClrModelManager._lock` angefasst, unter ihr nur noch getauscht.
- Das Log eines gescheiterten Builds hängt an den Dateien, die er hinterließ, nicht an der Uhr: MSBuild kopiert mit alter Schreibzeit.
- **Unterwegs gefunden:** Nach der Wahl eines anderen DbContext desselben Projekts wurde kein Build mehr bemerkt.

**Schema und Modell gleichzeitig (MS4, MS12–MS14)**
- `RemapAsync` nimmt auch ein behaltenes Modell und lässt ein laufendes Laden in Ruhe. Ein Laden ordnet am Ende noch einmal zu, wenn sich das Schema währenddessen änderte.

**LINQ-Konsole und Schattenkopie (MS3, MS8–MS11, MS16, MG-3)**
- Prozess und Ordner werden nur noch im Pool angefasst; die Schattenkopie sperrt je Ausgabeordner.
- `BuildOutputLocator` macht aus jeder unlesbaren Projekt- oder `deps.json`-Datei eine Meldung mit Grund.

**Build-Konfiguration (MG-1)**
- `ClrProjectLink.IsPlainConfiguration`, geprüft bei Import, Speichern, Suche und Bauen.

## Verwendung im Code
**„Ungenutzt“ nur, wenn es sicher ist (MD2–MD5, MD17, MD18, MS5)**
- `CodeUsageIndex.ForColumn(mapping, table, column)` ist die eine Antwort für Ansichten, Designer, Bericht und Agenten. `CodeUseState` kennt neben „genutzt“ und „ungenutzt“ drei Gründe für „nicht geprüft“.
- Der Export nennt, was EF selbst braucht (`PropertyExport.NeededByEf`), und Many-to-many-Navigationen (`SkipNavigations`).

**Mehr Stellen (MD6, MD13, MD16, MD19)**, **nach einem Build (MS6, MS7, MS15, MS18)**: siehe Review.

**Dateien anderer (MG-3 bis MG-6)**
- `Core/IO/SharedFile` liest Projekt, Solution, Klone und `HEAD`, ohne anderen das Schreiben zu verwehren.
- Zerstörte Assemblies kosten nur ihr Projekt.

**Agenten (OA9 des Reviews `outside-input`)**
- `column_usage` gibt Pfade relativ zur Solution aus und nennt in `note`, was nicht gelesen werden konnte.

## Folgen nach dem Update
- `ModelExport.CurrentFormatVersion` 5 und `AssemblyUses.CurrentFormatVersion` 6: Modell und Verwendung werden je Projekt einmal neu gelesen. Modelldateien bleiben bei Version 1, die neuen Felder sind optional.
- Einträge im Bericht können beim ersten Besuch als neu erscheinen (fehlende Views, nicht aufgeführte Tabellen).
- Wo ein Owned Type und die führende Entity dieselbe Spalte abbilden, kommt die Beschriftung jetzt von der führenden.

## Nicht nachgestellt
- **Ohne Test:** MS18 (Branch im Bericht) und MS19 (Visual Studio über COM).
- **Nur am Code:** MD5, MD9, MD16 und MD3 außer Nr. 4 (Tests erst mit dem Fix), dazu der Wettlauf in MS15.
- **Nicht gemessen:** ob `;` in der Konfiguration weitere MSBuild-Eigenschaften setzt (MG-1, mit abgewiesen); dass eine fremde Freigabe wirklich nicht angefragt wird (MG-4, der Test prüft nur, dass das Projekt als fehlend zählt).
- Der Filter „= Leerzeichen“ auf einer `CHAR`-Spalte (MD7) lief nicht gegen Oracle.

## Offen
- **MG-2** (seitdem gebaut: `fix-model-export-no-database.md`): Der Modell-Export lässt Code des Projekts gegen dessen echte Datenbank laufen, wenn Konstruktor, Factory oder `OnModelCreating` auf sie zugreift. Vorschlag: dieselbe Wache wie in der LINQ-Konsole. Folge: Ein Projekt, das für sein Modell eine Datenbank braucht, lädt nicht mehr und nennt den Grund.
- MS1: Ist die Freigabe 1,5 s nach dem Ausfall noch weg, steht „fehlgeschlagen“ da, und erst „Neu laden“ oder ein neues Verbinden beobachtet wieder. Das war vorher schon so.
- MS2: Ob das Entsorgen eines Watchers auf einer stillen Freigabe den UI-Thread aufhält, ist nicht messbar ohne eine solche Freigabe.
- MS17: Im `artifacts`-Layout wird ein *zusätzliches* Target Framework weiter nicht bemerkt.

Ideen und Reste stehen in `docs/backlog/clr-model.md` („R21“).

## E2E

Testinstanz mit eigener Datenbank und einer Kopie der Beispiel-Solution, um eigene Entities erweitert (2026-12-25, zusammen mit R22 und R23 gebaut):
- `false` als Leerzeichen: Zelle öffnen und Enter ändert nichts, gewähltes `false` steht nach dem Commit als Leerzeichen in der Spalte (`DUMP`), der Filter „= false“ findet genau diese Zeilen.
- Ein Build des verknüpften Projekts lädt das Modell von selbst neu.
- Klassenhierarchie: Die Tabelle heißt nach der Basisklasse, Spalten abgeleiteter Klassen sind zugeordnet, der Diskriminator gilt nicht als ungenutzt.
- Join-Tabelle ohne Klasse: „In LINQ-Konsole öffnen“ schreibt `db.Set<Dictionary<string, object>>("…")`.
- Modell-Seite, Bericht und Verwendung ohne Auffälligkeit.

Nicht geprüft:
- Filter mit „in“ und beiden Werten, Export als Modelldatei, Complex Types in der Spalten-Ansicht.
- Nur-Lese-User mit Grant ohne Synonym (eigene Gruppe im Bericht).
- Netzfreigabe mit getrenntem VPN; „Neu bauen“ mit Compile-Fehler; Visual Studio (Stelle öffnen, Konsole während eines Builds).
- Bericht und Designer während eines Builds; `column_usage` über einen Agenten.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
**Zuordnung und Werte**
- **MD1:** Rangfolge Wurzel der Hierarchie, eigener Schlüssel, geteilte Tabelle, schlüssellos, abgeleitet, owned. Alternative: nur die Basisklasse vorziehen; geteilte Tabellen und schlüssellose Typen blieben falsch.
- **MD7:** Ein Member, der als leerer Text gespeichert wird, steht nicht mehr zur Wahl. Alternative: anbieten und NULL schreiben wie bisher.
- **MD9:** Eigene Gruppe im Bericht, ohne Kachel und ohne Rot; die Tabelle wird nicht geöffnet und nicht abgeglichen. Alternative: solche Tabellen in die Liste aufnehmen (Backlog).
- **MD10:** Pfad gedämpft und Werte roh; eine fehlende Spalte eines Complex Type zählt als „Property ohne Spalte“. Alternative: wie Properties behandeln (Backlog).
- **MG-7:** keine Obergrenze für Entities. Alternative: 20.000 in `ModelFileCheck`.

**Zustand**
- **MS1:** Ein Watcher, der ohne vorheriges Ereignis in den ersten 10 s ausfällt, wird nicht ersetzt; eine Freigabe, die Überwachung ablehnt, gäbe sonst alle 1,5 s ein neues Laden. Alternative: immer ersetzen, mit wachsendem Abstand.
- **MS1:** Bei unverändertem Build lädt die App dann aus dem Cache, ohne die Konsole neu zu starten. Alternative: wie ein neuer Build.
- **MS4:** Nach DDL auf einem behaltenen Modell bleiben Phase, Fehler und „Stand“. Alternative: „Stand“ mitziehen.
- **MS7:** Das Log bleibt, solange die Build-Ausgabe leer oder gleich ist. Alternative: nach der Uhr.
- **MG-1:** Erlaubt sind Buchstaben, Ziffern, Leerzeichen und `_ - . + ( )`, am Anfang Buchstabe oder Ziffer, höchstens 100 Zeichen. Eine andere, schon gespeicherte Konfiguration lädt nicht mehr und nennt den Grund; eine Import-Zeile damit ist „nicht unterstützt“, seit R23 erst mit dem Haken für Pfade. Alternative: nur die Verknüpfung fallen lassen.
- **MG-1:** Die Vorschau zeigt die Konfiguration immer, auch „Debug“. Alternative: nur eine abweichende.

**Verwendung**
- **OA9:** relative Pfade für Agenten. Alternative: volle Pfade wie bisher.
- **MS6:** Nach einem neuen Build verschwindet die Liste „ungenutzt“ im Bericht bis zum Einlesen. Alternative: alte Liste mit Warnung.
- **MD4:** Ohne Solution steht der Hinweis dauerhaft, auch bei einem Projekt, das wirklich allein ist. Alternative: nur im Tooltip.
- **MG-4:** Projekte einer Solution auf einer fremden Freigabe werden nicht gelesen, sondern als fehlend genannt. Alternative: lesen wie bisher.
- **MD17:** Von den erzeugten Methoden eines `record` fällt nur `PrintMembers` weg. Alternative: auch `Deconstruct`; Spalten positionaler Records hießen dann fälschlich „ungenutzt“.

## Nachtrag: Code-Review

Review über `7a9dafc6..f580fe98`: 4 M, 8 K, alle zwölf Befunde trafen zu. Jeder Fix hat einen Test, der ohne ihn scheitert.

| # | Schwere | Ergebnis | Commit | Wie |
|---|---|---|---|---|
| 1 | M | behoben | `f558ecdf` | Mit EF Core 10 lud kein Modell. `FindDiscriminatorProperty` wird per Reflexion gesucht, auf `IEntityType` und seinen Basis-Interfaces. Verglichen mit den echten Paketen 8.0.0, 9.0.23 und 10.0.16: Es war die einzige fehlende von 87 Member-Referenzen, vorher vorhandene Lücken gab es keine. `ModelReader` lief außerdem in einem Wegwerf-Projekt mit EF 9 und 10 gegen ein von Hand gebautes Modell. `ModelHostReferencesTests` hält die Liste ohne Netz fest. |
| 2 | M | behoben | `90cbec4e` | `TypeName` schreibt Typen in generischen Klassen richtig (`Audit<int>.Line`), `ShortName` nennt sie `Line` statt `Audit`. |
| 3 | M | behoben | `15a13072` | Ein Owned Type zählt für Abfragen und Navigationen, wenn die Tabelle keine andere Entity hat. |
| 4 | M | behoben | `5065fe09` | Scheitert die Nachfrage, gilt der Name als fehlend, und das Modell ist da; nur eine verlorene Verbindung beendet das Laden. Je 500 Namen eine Abfrage, egal wie viele Schemas. Ohne Log-Eintrag: Der Core hat keinen Logger. |
| 5 | K | behoben | `2069a1eb` | Zwischen `=`, `≠` und `in` bleiben die genauen Werte, wenn ihre Zahl passt und keiner das Trennzeichen enthält. |
| 6 | K | Suche behoben, Filter im Backlog | `6271487a` | Agenten finden eine Tabelle über jede Entity darauf, die führende zuerst. `OfType<…>` und die Suche der Oberfläche stehen im Backlog. |
| 7 | K | behoben, anders als vorgeschlagen | `b095a7dd` | 64 KB als Grenze reichen nicht: Bei 1 MB Stapel lief der Decoder schon unter 2.000 Ebenen über, und die Länge sagt nichts (viele Parameter sind lang, aber flach). `SignatureNesting` zählt die Ebenen ohne Rekursion, höchstens 300, auch über ineinander führende Signaturen. Geprüft an 4,4 Mio. echten Signaturen: alle genau gelesen, die tiefste hatte 7. |
| 8 | K | behoben | `26827fdc` | `ArtifactsRoot` liest über `SharedFile`, die Kopie `OpenShared` ist weg. |
| 9 | K | behoben | `7682995e` | `GitFolder.Followed` auch für Quellordner. Paketordner bleiben wie sie waren, siehe zweiter Durchgang. |
| 10 | K | behoben | `fdb47e59` | Fehlende, nicht aufgeführte und anders geschriebene weitere Tabellen stehen im Bericht wie die erste. |
| 11 | K | behoben | `acf0244e` | Die Statusleiste zählt `EntityNotListed` nicht mehr. |
| 12 | K | behoben | `0bd836ea` | `DropNotes` nennt beim Löschen auch Spalten, die nur EF Core braucht, die nicht geprüft sind oder zu einem Complex Type gehören, beim Umbenennen das Mapping. |

Zweiter Durchgang, nur die Korrekturen: 1× M, 2× K, alle behoben.
- **M:** Paketordner auf einer fremden Freigabe zu übergehen, brach ein gewöhnliches Firmen-Setup: Neben `globalPackagesFolder` auf einer Freigabe trägt Visual Studio einen lokalen Ordner ein, der ModelHost bekam nur den und fand EF Core nicht. Zurückgenommen; den Eintrag hat das Restore dieses Rechners geschrieben.
- K: `ModelHostReferencesTests` vergleicht auch überschriebene Methoden (Interceptors der LINQ-Konsole) mit EF Core 9 und 10.
- K: Der Designer nennt beim Umbenennen jede gemappte Spalte, auch eine ungenutzte.

**Vorschlag, nicht bestätigt:**
- **Befund 4:** Ohne Antwort steht im Bericht „gibt es nicht“, auch wenn die Tabelle nur nicht aufgeführt ist. Alternative: ein eigener Text „nicht geprüft“.
- **Befund 12:** Auch ein Schlüssel ohne Verwendung im Code wird genannt, ebenso jede Spalte, solange der Index zu einem älteren Build gehört. Alternative: nur Token, Diskriminator und Abfragefilter.

**Nicht geprüft:** ein echtes Projekt mit EF Core 10 und Oracle-Provider über den ganzen Hilfsprozess, samt LINQ-Konsole.
