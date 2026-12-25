# Tiefen-Review C#-Modell und Verwendung im Code 3.84.0 (2026-12-25)

Teil eines Nachtlaufs. Der Nutzer hat am 2026-12-25 vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Der Ablauf wurde noch nie vollständig gelesen. Er reicht vom Verknüpfen eines Projekts oder einer Modelldatei über Build, Schattenkopie und Hilfsprozess bis zu jedem Namen, Typ und Enum-Text in der App, dazu die „Verwendung im Code“ von der Solution bis zur geöffneten Stelle.

**Grenzen, Invarianten und Blickwinkel sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`clr-model`).

Zuerst entstand eine **Landkarte** (Anhang): 17 Eintrittspunkte, rund 11.300 Zeilen. Das liegt über dem Richtwert von 10.000; einige Dateien wurden nur in Teilen gelesen (am Ende des Anhangs). Dann lasen drei Agenten nach Blickwinkel, nur lesend:
- **MD** – Daten (Invarianten 1 und 3)
- **MS** – Zustand und Wettläufe (2 und 5)
- **MG** – Sperren und Eingaben von außen (4 und 6)

Tests bewertet die Mutations-Stichprobe unten. Gelesen wurde `3bd7d945`, umgesetzt ab `9f342cf5` (3.84.0 plus Unreleased). In den gelesenen Ordnern unterscheiden sich beide nur im Beenden der LINQ-Konsole.

**Belege:**
- **Nachgestellt** = ein Test scheiterte am alten Code, oder er scheitert, sobald der Fix zurückgenommen ist.
- **Gemessen** = mit einer Probe oder am Export des Hilfsprozesses gesehen.
- **Am Code** = im Code bestätigt, aber ohne roten Lauf. Meist kompiliert der Test ohne den Fix nicht; wo es gar keinen Test gibt, steht es dabei.

**Ergebnis:** kein S, 22× M, 24× K. Umgesetzt als R21 (Branch `wp/r21-review-clr-model`, Protokoll `docs/work-packages/r21-review-clr-model.md`). Offen ist **MG-2**, das der Nutzer entscheiden muss.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R21 |
|---|---|---|
| 1 | Was die App vom Modell zeigt, sagt der Build des Projekts für genau diese Tabelle und Spalte; Abweichungen werden genannt, nichts still geraten | Lücke: MD1, MD7–MD12, MD14, MD15 |
| 2 | Modell, Beziehungen, Verwendung, Konsole und Seite gehören zur selben Verknüpfung, zum selben Build und zur selben Verbindung; nichts Altes bleibt ohne Hinweis | Lücke: MS1, MS3–MS7, MS11–MS15, MS17, MS18. Der Schutz gegen ein überholtes Laden hält |
| 3 | „Ungenutzt“ und „kein Index“ nur, wenn es sicher ist; jede Stelle führt zur richtigen Zeile im richtigen Klon | „Kein Index“ hält. „Ungenutzt“ nicht: MD2–MD5, MS5, MS6. Stellen fehlen oder sind falsch: MD6, MD13, MD16–MD19 |
| 4 | Das Projekt wird nur gelesen: kein Build blockiert, nichts geändert, nichts ungefragt gebaut, kein Code davon erreicht eine echte Datenbank | Ändern, Löschen und Bauen halten. Lücke: **MG-2 (offen)**; Rand MG-5 |
| 5 | Jeder Hilfsprozess endet mit Konsole, Verbindung oder App; weder UI-Thread noch andere Verbindungen warten auf ihn | Das Ende der Prozesse hält (Job Object). Lücke beim Warten: MS2, MS8–MS10, MS16, MS18; Rand MS19, MS20 |
| 6 | Dateien von außen führen keinen Code aus, der über das Verknüpfen hinausgeht, erreichen keine Pfade anderswo und bringen die App nicht zu Fall | Lücke: MG-1, MG-3; Rand MG-4, MG-6, MG-7 |

Vier Ursachen tragen die meisten Befunde:
- **Eine Tabelle galt als eine Entity.** Bei Vererbung, Owned Types und geteilten Tabellen stimmt das nicht (MD1, MD2).
- **„Nicht gelesen“ und „nicht aufgeführt“ hieß „gibt es nicht“ oder „ungenutzt“** (MD3–MD5, MD9, MD10, MS5).
- **Der letzte gute Stand blieb stehen, ohne dass es jemand sagte** (MS1, MS4, MS6, MS7).
- **Dateizugriffe lagen unter einer Sperre oder im UI-Thread** (MS2, MS8, MS16, MS18).

## Befunde

Orte ab `src/`: `CM` = `FerretSharp.Core/ClrModel`, `MH` = `FerretSharp.ModelHost`, `UI` = `FerretSharp.UI`. Die Zeilen in den Berichten galten dem gelesenen Stand und sind hier weggelassen.

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| MD1 | `CM/ClrModelMapping` | **Teilen sich mehrere Entities eine Tabelle, vertrat sie die alphabetisch erste.** Bei `Auto` und `Lkw` auf `FAHRZEUG` gab „In LINQ öffnen“ `db.Autos`, das nur die Autos findet. Ebenso bei geteilten Tabellen und schlüssellosen Typen.<br>→ Eine Rangfolge (`Rank`): Wurzel der Hierarchie, Entity mit eigenem Schlüssel, geteilte Tabelle, schlüssellos, abgeleitet, owned. | nachgestellt | behoben |
| MD2 | `UI/State/Model/CodeUsageRows`, `AgentToolbox` | **Spalten von Owned Types, abgeleiteten Typen und geteilten Tabellen hießen „ungenutzt“**, obwohl der Code sie nutzt; der Designer löschte sie ohne Warnung.<br>→ `CodeUsageIndex.ForColumn(mapping, table, column)` vereinigt alle Entities der Tabelle, auch für Abfragen, Navigationen und den Bericht. | nachgestellt | behoben |
| MD3 | `CM/Usage/CodeUsageIndex`, `MH/ModelReader` | **„Ungenutzt“ für Spalten, die EF selbst braucht oder die der Scan nicht sehen kann:** (1) globaler Filter, (2) Concurrency-Token und Diskriminator, (3) nur über ein Feld oder einen Indexer gemappt, (4) Abfrage-Property am Context.<br>→ Der Export kennzeichnet, was EF braucht (`NeededByEf`), auch der Scanner erkennt den Filter; ohne Getter heißt es „nicht geprüft“; Abfragen am Context zählen. | (4) nachgestellt, sonst am Code | behoben |
| MD4 | `CM/Usage` | **„Ungenutzt“ ohne Vorbehalt, obwohl der Code nicht gelesen wurde:** keine Solution gefunden, oder Entity bzw. Basisklasse außerhalb der gelesenen Projekte.<br>→ Eigene Zustände (`CodeUseState`), nur `Unused` markiert; ohne Solution ein Hinweis. | nachgestellt (ohne Solution) | behoben |
| MD5 | `CM/Usage/CodeUsageBuilder` | **Veraltete Builds machten „ungenutzt“ nicht unsicher**, obwohl ADR 0030 es so festlegt.<br>→ `CodeUsageResult.Stale`, Vorbehalt in Tooltip, Hinweisleiste, Bericht und für Agenten. | am Code | behoben |
| MD6 | `CM/Usage/CodeUsageIndex` | **Abfragen über `IAppDbContext` oder einen Basis-Context fehlten.**<br>→ Vorfahren des Contexts zählen mit, auch bei `Set<T>()`. | nachgestellt | behoben |
| MD7 | `CM/ValueTable`, Filter in der UI | **Ein als Leerzeichen gespeicherter Member wurde als NULL geschrieben.** Bei `CHAR(1)` mit `false → " "` hatten „NULL“ und „false“ denselben Wert; schon Öffnen und Enter schrieb NULL. Nahe an S.<br>→ Schlüssel und Wert sind getrennt; ein als `''` gespeicherter Member steht nicht zur Wahl. | nachgestellt | behoben |
| MD8 | `CM/ClrModelMapping` | **Eine fehlende View blieb still, wenn die Tabelle daneben existiert**, obwohl EF über die View liest und jede Abfrage scheitert.<br>→ Wird immer gemeldet. | nachgestellt | behoben |
| MD9 | `CM/ClrModelMapping`, `SchemaCache` | **„Tabelle gibt es nicht“ für Tabellen, die nur nicht in der Liste stehen** (Grant ohne Synonym, Synonym über DB-Link).<br>→ Fehlende Namen werden nachgeschlagen (`GetExistingAsync`) und stehen im Bericht in einer eigenen Gruppe. | am Code; Abfrage gegen Oracle getestet | behoben |
| MD10 | `MH/ModelReader` | **Spalten von Complex Types und JSON-Containern und die zweite Tabelle einer geteilten Entity galten als nicht gemappt.**<br>→ Optionale Felder im Export (`OtherColumns`, `SplitTables`). JSON und `SplitToTable` waren ein Verdacht, mit dem Oracle-Provider 8.23 bestätigt. | gemessen | behoben |
| MD11 | `MH/ModelReader`, `CM/Host/ModelFileCheck` | **Eine Many-to-many-Tabelle ohne Join-Klasse hieß „Dictionary“ und sperrte den Export des ganzen Modells als Datei.**<br>→ Sie heißt nach ihrer Entity; `SetType` und `IsSharedType` geben den richtigen `Set<…>("…")`-Aufruf. | gemessen | behoben |
| MD12 | `CM/ClrModelMapping` | **Gleichnamiges privates und öffentliches Synonym: die falsche Tabelle.**<br>→ `FindSynonym` wie Oracle, nur im Schema der Verbindung. | nachgestellt | behoben |
| MS1 | `CM/Host/BuildOutputWatcher`, `CM/ClrModelManager` | **Ein ausgefallener Watcher wurde weiterverwendet.** War Ordner oder Freigabe kurz weg, bemerkte die App keinen Build und keine Modelldatei mehr.<br>→ `NeedsReplacing`, das nächste Laden legt einen neuen an. | nachgestellt (echtes Windows-Ereignis) | behoben |
| MS2 | `CM/ClrModelManager` | **Zugriff auf eine Freigabe unter der Sperre, auf die der UI-Thread wartet:** Trennen fror das Fenster bis zum Timeout ein.<br>→ Ordner prüfen und Watcher anlegen vor der Sperre. | nachgestellt (Naht im Code) | behoben |
| MS3 | `CM/Host/LinqConsoleRestart` | **Eine Abfrage kurz nach dem Build startete die Konsole doppelt neu.**<br>→ Solange ein Neustart auf das Modell wartet, startet kein zweiter. | nachgestellt | behoben |
| MS4 | `CM/ClrModelManager` | **DDL erreichte ein Modell nicht, das nach einem gescheiterten Laden behalten wurde;** ein Sprung über eine gelöschte Spalte führte zu ORA-00904.<br>→ Auch dann neu zuordnen; Phase und Fehler bleiben. | nachgestellt | behoben |
| MS5 | `CM/Usage/CodeUsageService`, `CodeUsageRows` | **„Ungenutzt“ aus dem alten Index gegen das neue Modell,** auch nach einem Wechsel der Verknüpfung und für Agenten.<br>→ Markiert wird nur, wenn der Index zum Modell gehört; ein Ergebnis einer alten Verknüpfung wird verworfen, ein Aufbau für ein anderes Modell wiederholt. | nachgestellt | behoben |
| MS6 | `ReportPage`, `ColumnInspector`, `TableDesigner` | **Bericht, Inspektor und Designer folgten einem neuen Build nicht;** der Bericht zeigte Altes mit grünem Punkt.<br>→ Inspektor und Designer lesen nach, der Bericht warnt. | nachgestellt | behoben |
| MS7 | `CM/ClrModelManager`, `CodeUsageService` | **Das Log eines gescheiterten Builds blieb stehen,** auch nach einem Erfolg in Visual Studio oder unter einem anderen Projekt.<br>→ Es geht mit einem neueren Build oder einer anderen Verknüpfung. | nachgestellt | behoben |
| MG-1 | `CM/ClrProject`, `CM/Host/BuildOutput`, Import | **Die Build-Konfiguration einer importierten Verbindung wurde ungeprüft Pfad und Argument.** Ein absoluter Pfad oder `..\..` führte zu einer DLL außerhalb des gezeigten Projekts, die beim Verbinden lief; die Vorschau zeigte sie nicht. M statt S, weil der Import von Pfaden einen eigenen Haken mit Hinweis hat.<br>→ Nur ein einfacher Name (`IsPlainConfiguration`), geprüft bei Import, Speichern, Suche und Bauen; die Vorschau zeigt sie. | nachgestellt; dass `;` weitere MSBuild-Eigenschaften setzt, ist nicht gemessen, aber mit abgewiesen | behoben |
| MG-2 | `MH/Program.ReadModel`, `MH/ContextFactory` | **Der Modell-Export lässt Code des Projekts gegen dessen echte Datenbank laufen.** Greift Konstruktor, Factory oder `OnModelCreating` auf die Datenbank zu (`ExecuteSqlRaw`, `EnsureCreated`, `Migrate`), läuft das beim Verbinden und nach jedem Build; die Wache der LINQ-Konsole (`ScriptGuard.Guard`) fehlt dort.<br>→ Vorschlag: dieselbe Wache vor dem Erzeugen des Contexts. | am Code | **offen**, Entscheidung des Nutzers |
| MG-3 | `CM/Host/BuildOutput`, `LinqConsoleService`, `CodeUsageBuilder` | **Eine Projektdatei, die gerade kein XML ist** (Konfliktmarken), ließ die Konsole auf „startet“ stehen und den LINQ-Tab mit „unerwarteter Fehler“ enden. Ein absoluter `AssemblyName` nahm den Index der ganzen Solution mit.<br>→ `BuildOutputLocator` meldet den Grund; im Index fehlt nur das eine Projekt. | nachgestellt | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| MD13 | „Herkunft im Code“ verglich ein Statement auf der View mit den Spalten der Tabelle. → Spalten des Objekts, auf dem das Statement läuft. | nachgestellt | behoben |
| MD14 | Unterschied sich nur das Schema in der Schreibweise, stand zweimal derselbe Name da. → Beide mit Schema. | nachgestellt | behoben |
| MD15 | `HasConversion<string>()` oder `<int>()` auf einem `bool` zeigte Rohwerte. → true/false; der Oracle-Provider speichert dort 0/1. | gemessen | behoben |
| MD16 | Many-to-many-Navigationen (`artikel.Tags`) fehlten. → `SkipNavigations` im Export, in der Verwendung ausgewertet. | am Code | behoben |
| MD17 | `PrintMembers` eines `record` zählte als Verwendung jeder Property. → Ausgenommen; `Deconstruct` zählt weiter. | nachgestellt | behoben |
| MD18 | Mapping-Methoden außerhalb des Contexts zählten als Gebrauch. → Methoden mit einem Mapping-Builder als Parameter sind Mapping. | nachgestellt | behoben |
| MD19 | Quelldateien eines Submoduls (`/_1/`) oder mit eigenem `PathMap` wurden nicht gefunden. → Suche nach dem Typ auch im verknüpften Klon, mit Zeile, wenn der ganze Pfad passt. | nachgestellt | behoben |
| MS8 | Einen LINQ-Tab öffnen zählte den Ausgabeordner im UI-Thread auf. → Im Pool. | nachgestellt | behoben |
| MS9 | Trennen während eines LINQ-Laufs wartete bis zu 2 s im UI-Thread. → Im Pool. | nachgestellt | behoben |
| MS10 | Einen Konsolenstart abzubrechen dauerte immer 2 s. → Vor der Bereit-Meldung wird der Prozess sofort beendet. | nachgestellt | behoben |
| MS11 | Ein Build während des Konsolenstarts ging unter, der erste Lauf rechnete mit dem alten. → Nach dem Start geprüft. | nachgestellt | behoben |
| MS12 | DDL direkt nach dem Beginn eines Ladens brach es ab. → Ein laufendes Laden wird gemerkt. | nachgestellt | behoben |
| MS13 | Ein Laden, unter dem das Schema neu gelesen wurde, endete gegen das alte. → Ordnet noch einmal zu; der Verdacht hat sich bestätigt. | nachgestellt | behoben |
| MS14 | Nach dem Entfernen der Verknüpfung konnte das alte Mapping gewinnen. → Vor dem Setzen gegen das aktuelle geprüft. | nachgestellt (Naht im Code) | behoben |
| MS15 | `CodeUsageService.State` wurde aus zwei Threads ohne Sperre geändert. → Jeder Übergang unter der Sperre. | am Code, Wettlauf nicht nachgestellt | behoben |
| MS16 | Eine Sperre für alle Schattenkopien: Ein Projekt im Bau hielt andere Verbindungen auf. → Je Ausgabeordner. | nachgestellt | behoben |
| MS17 | Ein neues Target Framework und der erste Build ins `artifacts`-Layout wurden nicht bemerkt. → Beide werden beobachtet, bis auf den Rest im Protokoll. | nachgestellt | behoben |
| MS18 | Der Bericht las den Git-Branch im Render-Thread und nur einmal. → Im Pool, folgt der Verknüpfung. | am Code, kein Test | behoben |
| MS19 | Tab schließen, während Visual Studio beschäftigt ist: `ObjectDisposedException`. → Endet als Abbruch. | am Code, kein Test (COM) | behoben |
| MS20 | „Aktualisieren“ der Serverlast wartete außerhalb der Sperre. | am Code | schon in `fix-flaky-tests` behoben |
| MG-4 | Freigaben: `\??\UNC\…` umging `IsShare`; Projekte einer fremden Solution wurden auf ihrer Freigabe gesucht. → Präfix erkannt; ein Projekt auf fremder Freigabe zählt als fehlend. | Präfix nachgestellt; dass nichts angefragt wird, ist nicht messbar | behoben, Quell- und Paketordner des verknüpften Projekts selbst mit dem Code-Review von R21 (Befund 9) |
| MG-5 | Projekt-, Solution-, Quell- und `HEAD`-Dateien wurden gelesen, ohne anderen das Schreiben zu lassen. → `SharedFile`. | nachgestellt | behoben |
| MG-6 | Eine zerstörte Assembly konnte die App mit einem Stapelüberlauf beenden oder den Index endlos beschäftigen. → Tiefe und Anzahl geprüft, der Scan ist abbrechbar. | nachgestellt (der Testprozess endete) | behoben |
| MG-7 | Eine große Modelldatei wurde ohne Abbruch zugeordnet. → Abbrechbar und linear: 40.000 Entities gegen 5.000 Tabellen in 0,17 statt 10,9 s. | nachgestellt, gemessen | behoben, ohne Obergrenze |

**Beim Umsetzen gefunden (ohne Nummer), behoben:** Nach der Wahl eines anderen DbContext desselben Projekts fragte der Watcher nach der alten Verknüpfung; kein Build wurde mehr bemerkt. Nachgestellt.

**Aus einem anderen Review mitbehoben:** Befund OA9 des Ablaufs `outside-input`: `column_usage` gab Agenten volle Quellpfade samt Benutzernamen. Sie sind jetzt relativ zur Solution.

## Verworfen und nicht behoben

- **Verworfen: keiner.** Alle Befunde ließen sich am Code bestätigen.
- **Offen: MG-2.** Mit der Wache lädt ein Projekt nicht mehr, das für den Modellaufbau wirklich eine Datenbank braucht. ADR 0009 sagt „das Modell zu bauen verbindet nie“; das stimmt für EF, nicht für Code des Projekts. Reines ADO.NET sähe auch die Wache nicht (Grenze aus ADR 0011).
- **Rest von MG-4** (Ordner, die das verknüpfte Projekt selbst nennt): mit dem Code-Review von R21 behoben.
- **Verdacht, nicht verfolgt:**
  - Das Entsorgen eines Watchers auf einer stillen Freigabe könnte den UI-Thread aufhalten; ohne solche Freigabe nicht messbar.
  - Stehen in der Build-Ausgabe symbolische Links, könnte ein neuer Build unbemerkt bleiben.

## Ohne Befund geprüft (Auszug)

- **Löschen und Schreiben:** nur unter dem eigenen Temp-Ordner und im Cache, nie im Projekt. Gebaut wird nur auf Klick.
- **DLLs:** Export und Konsole laufen aus der Kopie, der IL-Scan hält nichts offen.
- **LINQ-Konsole gegen eine echte Datenbank:** Die Wache startet vor dem ersten Context, Platzhalter stehen in Optionen und Verbindung.
- **Modelldatei:** Größe und Version vor dem Lesen, Namen geprüft, kein Weg zu SQL, HTML oder einem Prozess.
- **Überholtes Laden**, Laden nach dem Ende, Abstürze und Leerlauf-Ende des Hilfsprozesses.
- **Werte:** Enum als Text oder Zahl, Aliase, Flags, Facetten nur wie konfiguriert.
- **IL-Scan:** Aufrufer aus Lambdas, async, Iteratoren und Top-Level-Statements; PDB daneben, eingebettet oder fehlend.

## Mutations-Stichprobe

<!-- MUTATION -->

## Anhang – Landkarte (Stand `3bd7d945`)

### Kette
- **Modell:** Verknüpfung im Profil (`ClrProject`, `ClrModelFile`) → `ClrModelManager.OnConnectionChanged` → `LoadAsync` → `BuildOutputLocator.Find` → `ModelCache`, `ModelHostRunner.ReadModelAsync` (`BuildOutputShadow`, `DotNetCli`, ModelHost) oder `ModelFile.ReadAsync` → `ClrModelMapping.BuildAsync` → `State` und `SchemaCache.SetForeignKeys` → `PresentationService` → Grid, Formular, Filter, Explorer, Bericht.
- **Neuer Build:** `BuildOutputWatcher` → `OnBuildOutputChanged` → `LinqConsoleRestart` und `LoadAsync`.
- **Verwendung:** `CodeUsageService` → `SolutionFile` → `CodeUsageBuilder` → `AssemblyMethods`, `IlUsageScanner`, `MethodSource` → `CodeUsageIndex` → Ansichten; `CodeOriginFinder`; `CodeUsageOpener` → `WorkCloneMapping` → `ICodeEditorLauncher`.

### Eintrittspunkte
1. Verbinden, Trennen, Verbindung verloren und zurück
2. Verknüpfung gesetzt, geändert, entfernt: Dialog, Import, Vorlage
3. Modell-Seite: neu laden, neu bauen, abbrechen, als Datei exportieren
4. Berichtsseite: neu laden
5. Build in Visual Studio, erster Build überhaupt, `dotnet clean`
6. Modelldatei ersetzt, fehlt, auf einer Freigabe
7. DDL, „Schema neu laden“, Abgleich des Schema-Caches (`RemapAsync`)
8. Mehrere Verbindungen mit demselben Projekt, zweites Fenster, zweites FerretSharp
9. LINQ-Tab geöffnet, Neustart nach einem Build, Ende mit Verbindung, App oder Leerlauf
10. Verwendung, Spalten-Inspektor, „ungenutzt“ in Spalten, Designer und Bericht, Agenten
11. Herkunft im Code: Serverlast, Statements der App
12. „Projekte bauen“
13. Solution gewählt
14. Arbeits-Klon gewählt oder entfernt, Branch gewechselt
15. Stelle öffnen: Visual Studio, VS Code, Standardprogramm
16. Start der App: Aufräumen alter Kopien
17. Ende und Absturz der App

**Von den Agenten ergänzt:**
- `BeginReconnect` (synchrones `Changed` im UI-Thread), `SchemaAfterConnect`, Umstellung des Target Frameworks
- Verbindungsdialog beim Tippen (`PathProbe`)
- Agenten-Werkzeuge zum Modell, Spaltensuche der Schnellsuche, `SqlEnumHints` und `SqlSchemaHover`, Audit-Tabellen (`ModelTableOf`)
- `ProjectCodeChange` und `CodeTarget`, `AppCode`

### Dateien
- `FerretSharp.Core/ClrModel/` (oberste Ebene): alle außer den Ordnern der Code-Erzeugung
- `FerretSharp.Core/ClrModel/Host/` und `Usage/`: alle Dateien
- `FerretSharp.ModelHost/`: `Program`, `ModelReader`, `ContextFactory`
- `FerretSharp.App/Services/`: `ChildJob`, `CodeEditorLauncher`
- `FerretSharp.UI/Components/`: `ModelPage`, `CodeOrigins`, `UsageBuildNote`, `UsageView`, `WorkCloneDialog`, `WorkCloneStatus`
- `FerretSharp.UI/State/`: `PresentationService`, `PresentationWatch`, `ClrActivityLog`, `CodeOriginRows`, `CodeUsageOpener`, `CodeUsageRows`, `ModelFileText`, `WorkCloneChoices`
- Nur die genannten Teile: `SchemaCache`, `ConnectionHub`, `WorkspaceLifecycle.Schema`, `AgentToolbox`, `ReportPage`, `App.xaml.cs`

### Nicht oder nur in Teilen gelesen
- `LinqCompletion`, `TypeSuggestion`, `AtomicJsonFile`, `SuggestedFileName`, `PathInput`.
- Nur in Teilen: `SchemaCache`, `ConnectionHub`, `AgentToolbox`, `ReportPage`, `ColumnsView`, `ColumnInspector`, `TableDesigner`, `LinqView`, `ConnectionImportPlan`, die LINQ-Konsole im ModelHost.
- Die ADRs 0009, 0010, 0016 und 0037 nur auszugsweise, die Integrationstests gar nicht.
