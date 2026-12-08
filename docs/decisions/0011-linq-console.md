# ADR 0011: LINQ-Konsole – EF übersetzt im Hilfsprozess, FerretSharp führt aus

- Status: akzeptiert
- Datum: 2026-10-05

## Kontext

WP-13: LINQ-Queries gegen den DbContext des verknüpften Projekts ausführen, vor allem Queries, die der Nutzer direkt aus seinem Code kopiert (mit `_context`, Parametern wie `customerId`, `request.From`, `ct`). Der Code muss dort laufen, wo DbContext, Converter, Enums und Extension-Methoden des Projekts geladen sind: im Hilfsprozess aus ADR 0009. Zugleich sollen die eigenen, uncommitteten Änderungen des Workspaces sichtbar sein und der Prod-Schutz (READ ONLY, Freischaltung) gelten. Beides hängt an der Oracle-Session des Workspaces im FerretSharp-Prozess, die sich nicht in einen anderen Prozess reichen lässt.

Erwogen:

1. **Hilfsprozess führt mit eigener Connection aus:** echte C#-Objekte, Include-Graphen, `SaveChanges`. Aber eine zweite Session mit eigener Transaktion: keine Sicht auf Workspace-Änderungen, Prod-Schutz und Commit/Rollback doppelt.
2. **Hilfsprozess übersetzt nur, FerretSharp führt aus.**

## Entscheidung

Weg 2 (Entscheidung des Nutzers):

- Der Hilfsprozess läuft die Query per **Roslyn-Scripting** (`Microsoft.CodeAnalysis.CSharp.Scripting`) gegen den DbContext. EF-Interceptors unterdrücken das Öffnen der Verbindung und jedes Kommando und schreiben SQL und Parameter (mit `OracleDbType`) mit; EF bekommt ein leeres Ergebnis. So entsteht genau das SQL des Projekts, auch für `FirstOrDefaultAsync`, `CountAsync`, `ExecuteUpdateAsync`. Im Spike mit dem Beispielprojekt belegt: Der Oracle-Provider braucht dafür keine Datenbank.
- FerretSharp führt das SQL auf der **Session des Workspaces** aus: Lesesperre (`IsReadOnlyStatement`), READ-ONLY-Snapshots gesperrter Workspaces und eigene uncommittete Änderungen gelten wie im Grid. `ExecuteUpdate`/`ExecuteDelete` laufen nach Bestätigung nur auf schreibbaren Workspaces, in deren Transaktion (Commit/Rollback wie beim Editieren).
- **Grenzen:** Ergebnisse sind die Zeilen des SQL, keine C#-Objekte. Kommandos, die von Ergebnissen abhängen (Split-Queries, `SaveChanges` geladener Entities), entstehen nicht – nur das erste Kommando. Spätere Option: Der Hilfsprozess reicht Kommandos live an FerretSharp durch und bekommt echte Zeilen zurück (Backlog).
- **Roslyn 4.11**, nicht neuer: Ab 4.12 bringt Roslyn `System.Reflection.Metadata` 9.0 mit, das in einer .NET-8-Runtime (EF-8-Projekte) nicht neben der Framework-Version 8.0 geladen werden kann (Spike: `FileLoadException`). 4.11 versteht C# 12. Roslyn liegt neben dem Host; dessen Resolver lädt es aus seinem Ordner, weil die deps.json des Projekts es nicht kennt.
- Der Hilfsprozess läuft für die Konsole **dauerhaft** (ein Prozess je verknüpftem Projekt, Modell und DbContext-Typ einmal geladen), Anfragen über eine Named Pipe (stdout gehört dem Code des Nutzers).
- **Editor: Monaco 0.57.0** (Entscheidung des Nutzers), lokal unter `FerretSharp.UI/wwwroot/lib/monaco/` wie AG Grid, AMD-Build (`min/vs`) ohne Bundler, ohne die Sprachdienste für TypeScript/CSS/HTML/JSON (6 MB statt 25 MB). Upstream ist der AMD-Build „deprecated“; die vendorte Version bleibt davon unberührt. IntelliSense für C# bräuchte einen Sprachserver und kommt später (Diagnosen von Roslyn werden als Markierungen gezeigt).
- Kopierte Queries: Unbekannte Namen (CS0103) werden erkannt; Namen, die wie der Kontext benutzt werden (`_context.Kunden`), werden auf den DbContext abgebildet, `ct`/`cancellationToken` auf einen Token; für die übrigen schlägt FerretSharp Deklarationen vor (Typ aus dem Vergleich, wo möglich).
- Die Konsole ist ein **Tab im Workspace**; Code und Variablen werden mit dem Workspace gespeichert.

## Konsequenzen

- Monaco ist eine neue Abhängigkeit des UI-Projekts (CLAUDE.md, Abschnitt 3); der eigene SQL-Highlighter bleibt für die SQL-Anzeige.
- Das abgefangene SQL wird ohne Umbau ausgeführt; Seiten nach der ersten werden durch erneutes Ausführen und Überspringen gelesen (ein `SELECT * FROM (…)` scheitert an doppelten Spaltennamen der EF-Joins, ORA-00918).
- `SaveChanges` und Objektgraphen sind nicht Teil von WP-13.
- Nachtrag (ADR 0016): Die Konsole läuft aus einer Schattenkopie des Build-Outputs. Nach einem Build startet ein neuer Hilfsprozess im Hintergrund; der alte beantwortet Ausführungen, bis der neue bereit ist. Der Start läuft nicht auf dem UI-Thread und lässt sich abbrechen.

## Nachtrag WP-28 (2026-10-08)

Monaco zeigt jetzt auch den PL/SQL-Quelltext gespeicherter Objekte an, **nur lesend** (`readOnly`, `renderValidationDecorations: 'on'`, damit die Kompilierfehler als Marker sichtbar bleiben). Entscheidung des Nutzers: Monaco statt des eigenen Highlighters `SqlCode`, weil Packages Tausende Zeilen haben (Monaco virtualisiert, `SqlCode` erzeugt ein Element je Token) und Zeilennummern, Ctrl+F und Sprung zur Fehlerzeile gebraucht werden. Monacos eingebaute Sprache `sql` folgt T-SQL; für PL/SQL registriert `monaco.js` eine eigene kleine Monarch-Grammatik `plsql` (Schlüsselwörter, Typen, Kommentare, Strings inkl. `q'[…]'`) – reine Darstellung, keine Logik. Keine neue Abhängigkeit.

## Nachtrag R5a (2026-10-13, Gesamt-Review 3.31.0, A1)
Die Interceptors der Konsole (Verbindung unterdrücken, Kommandos mitschneiden) kamen nur beim Weg über den Konstruktor mit `DbContextOptions` an. Ein Projekt mit `IDesignTimeDbContextFactory` (oder ein Context, der sich in `OnConfiguring` selbst einstellt) lief mit dem echten Connection-String: `ExecuteDelete`/`SaveChanges` gingen ohne Transaktion und Schreibschutz an die Datenbank. Jetzt:
- Mit Factory nimmt die Konsole deren Optionen (Provider-Einstellungen prägen das SQL), fügt die Interceptors hinzu und erzeugt den Context über den Konstruktor mit `DbContextOptions`; fehlt der, oder hat der Context nur einen parameterlosen Konstruktor, lehnt sie mit `ConsoleNeedsOptions` ab. Der Modell-Export bleibt, wie er war.
- Nach jedem Erzeugen prüft die Konsole, dass beide Interceptors in den Optionen stehen (falls `OnConfiguring` sie ersetzt), sonst Ablehnung.
- Tests gegen `tests/FerretSharp.FakeEfModel` (Factory, `OnConfiguring`), dessen Connection-String auf einen Port zeigt, an dem niemand lauscht – ohne den Fix scheiterte der Test mit ORA-50201.

## Nachtrag R11 (2026-12-08, Review 3.75.0 Schreibweg, A8)
Der Schutz aus R5a gilt nur für den Context, den die Konsole selbst baut. Ein Skript ist beliebiges C# und kann sich einen eigenen bauen (`new AppDbContext()`, `new MyFactory().CreateDbContext(args)`, eigene `DbContextOptionsBuilder`) oder eine Methode des Projekts aufrufen, die das tut – `SaveChanges`/`ExecuteDelete` liefen dann sofort committet gegen die Datenbank des Projekts, ohne Workspace, ohne Prod-Bestätigung und ohne SQL in der Konsole. Entscheidung des Nutzers: solche Skripte ablehnen. Zwei Netze (`ModelHost/ScriptGuard`):
- **Vor dem Lauf** (Roslyn, semantisch): `new` eines DbContext, eines `DbContextOptionsBuilder`, einer Design-Time-Factory, einer `DbConnection`/`DbDataSource`/`IDbConnection`, jeder Aufruf einer Instanzmethode an einer Verbindung oder einem Kommando (`Open`, `Execute…`, `CreateCommand`), jeder Ausdruck, der eine Verbindung oder Data Source liefert (`GetDbConnection()`, eine Fabrik, eine Eigenschaft – Empfänger einer Erweiterungsmethode wie Dapper `Execute`; ein Kommando als bloßer Wert bleibt erlaubt, `CreateDbCommand().CommandText` zeigt das SQL, Code-Review R11 #8), sowie `#load` und `#r` (Code, den die Prüfung nicht sieht) ist ein Fehler `FERRET01` an der Stelle im Code; nichts läuft.
- **Während des Laufs**: ein Beobachter auf EFs `DiagnosticListener` („Microsoft.EntityFrameworkCore“, jede Instanz) wirft bei `ConnectionOpening` und `CommandExecuting` eines Contexts, dessen Optionen die Interceptors der Konsole nicht tragen, bevor etwas gesendet wird. Ein Context mit diesen Interceptors darf weiter, auch einer, den das Skript mit den Optionen der Konsole baut.
- **Der Context der Konsole** trägt den Platzhalter-Connection-String, auch wenn eine Design-Time-Factory den echten des Projekts mitbringt: Die Interceptors halten nur EF auf, `GetDbConnection()` gäbe einer Methode des Projekts oder einer Erweiterung die echte Verbindung, die sie an EF vorbei öffnen könnte (Code-Review R11 #1). Ersetzt wird schon die relationale Extension der Factory-Optionen (Connection-String = Platzhalter, ein mitgebrachtes Verbindungsobjekt fällt weg): Sonst stünde der echte String weiter in den Optionen, und das Umstellen träfe das geteilte, womöglich offene Verbindungsobjekt des Projekts (#6, #7). Setzt `OnConfiguring` trotzdem einen eigenen String, stellt die Konsole den Context danach um (geprüft an der Verbindung selbst, nicht an `GetConnectionString()`, das nur die Optionen liest). Ein Verbindungsobjekt aus `OnConfiguring` bekommt den Platzhalter von EF selbst, das beim Einrichten den String der Optionen darauf schreibt; ein offenes nimmt ihn nicht – die Konsole meldet das als Einrichtungsfehler mit dem Grund, gesendet wird nichts (#7, #10). So erreicht keine Verbindung der Konsole eine Datenbank.
- Grenze: eine Stolperfalle gegen Gewohnheiten aus dem eigenen Code, keine Sandbox. Reflexion, `dynamic` und reines ADO.NET mit einem eigenen Connection-String in Methoden des Projekts sehen die Netze nicht; ebenso wenig den String, den ein `OnConfiguring` ohne `IsConfigured`-Prüfung wieder in die Optionen schreibt – die Verbindung der Konsole zeigt dann trotzdem ins Leere, nur die Optionen nennen ihn (`IDbContextOptions`, nur mit Absicht zu lesen; Code-Review R11 #9, Entscheidung des Nutzers: dokumentieren); das Skript läuft mit den Rechten des Nutzers auf seinem Rechner.
- Tests: `LinqConsoleOptionsTests` (Theorie der abgelehnten Skripte; Platzhalter in Verbindung und Optionen, auch mit geteiltem Verbindungsobjekt – `SharedConnectionContext`; `ThingCleanup.DeleteAll` in `FakeEfModel` baut seinen Context selbst – ohne die Wache kam ein ORA-Fehler vom Port, an dem niemand lauscht).
