# WP-98 Abfrage aus dem Beziehungsdiagramm ohne Navigationen → Release offen

Branch `wp/98-query-without-navigation`, begonnen am 2026-12-03. ADR 0040 (Nachtrag WP-98). Fortsetzung von WP-69 und WP-97.

## Planung

Aus der Backlog-Priorisierung vom 2026-12-03 (Fund des Nutzers am selben Tag, Backlog „C#-Modell, LINQ-Konsole, ModelHost“). Hat eine Beziehung im C#-Modell keine Navigation (nur die FK-Property, nur die Gegenseite oder gar nicht konfiguriert), fiel ihr Knoten samt Spalten aus dem LINQ heraus (`ClrModelText.QueryNodeNoNavigation`, Warnkasten über dem Code). Im Projekt des Nutzers fehlen Navigationen oft – der Abfrage-Bau lieferte dann bei vielen Abfragen nur einen Teil.

Plan vom Nutzer bestätigt (2026-12-03), damit auch die offenen Punkte aus der Roadmap:
- **Unterabfrage über den DbContext statt der Navigation**, immer wenn es keine gibt; wo es eine gibt, bleibt die Navigation – kein Schalter.
- **Typ des Contexts** aus dem Modell-Export (`ModelExport.ContextType`), im Code der Kurzname mit `using` auf seinen Namespace.
- **„Kind einmal lesen“** (`SelectMany`) geht mit.
- **Schritte über mehrere Knoten ohne Navigation** hintereinander gehen mit.
- **Finden der Navigation festigen:** über alle Entities der Zieltabelle, und von zwei EF-FKs über dieselben Spalten der mit Navigation.
- Ein Schritt über den Context ist ein Hinweis, keine Warnung; der Warnkasten bleibt für das, was fehlt.
- Die LinqKit-Form ist nur über den Text geprüft (das Beispielprojekt hat kein LinqKit), wie schon bei WP-69.

Abweichung vom Plan: Der Plan sah für LinqKit lokale Variablen für die Teilausdrücke vor (`var kundeName = KundeName(db); … kundeName.Invoke(a)`). Eine Probe mit LinqKit 1.2.5 zeigte, dass `KundeName(db).Invoke(a)` in `Linq.Expr(…).Expand()` selbst aufgelöst wird – die Methoden rufen sich deshalb direkt auf.

## Gebaut

- **Core `QueryCodeBuilder`:** `Resolve` sucht die Navigation über `FindNavigation` (alle Entities der Tabelle, Schlüssel mit Navigation zuerst); ohne Navigation baut `ResolveJoin` einen `Join` (Menge aus dem Context über `LinqFilter.Source`, Lambda, Property-Paare). `MemberOf` schreibt für einen Elternknoten `db.X.Where(k => …).FirstOrDefault()` (nullbar), `ChildPath` für ein Kind `db.X.Where(p => <Schlüssel> && <Bedingungen>)…`. Der Context steht beim Schreiben als Marke im Text (`Context`); `Head` macht ein Mitglied zur Methode mit `AppDbContext db`, wenn sein Text sie enthält, `HelperCall`/`FieldCall`/`Call` geben `db` weiter, am Ende wird die Marke zu `db`. Ein Filterparameter namens `db` weicht aus (`db2`). Lambdas eines Schritts ohne Navigation heißen nach dem letzten Wort der Entity (`AuftragPosition` → `p`).
- **`QueryCode.Joins`:** die Schritte über den Context, je ein Satz; die UI zeigt sie als Info über dem Code (`QueryDesignPanel`, `.query-joins`). Neue Hinweise, wenn es nicht geht: Spalte ohne Property (`QueryJoinNoProperty`), Typen nicht vergleichbar (`QueryJoinTypes`), Zeilenvorlage braucht `db` (`QueryTemplateContext`).
- **`ClrModelMapping.EntitiesOf`, `TablePresentation.Of`:** Werte und Bedingungen eines Knotens laufen über die Properties der Entity, die die Navigation hat.
- Tests: `QueryCodeTests` (alles ohne Navigation mit LinqKit, „einmal lesen“ und ohne LinqKit, Parameter neben `db` und gemischte Schritte, fehlende Property und unpassende Typen, beide Fälle beim Finden der Navigation), `QueryDesignTests.Without_navigations_linq_reads_through_the_context_and_finds_the_same_rows` (Konsole des Beispielprojekts gegen das SQL, auch „einmal lesen“).
- E2E (2026-12-03, Testinstanz mit eigener Beispiel-DB, echte Klicks): MITARBEITER mit gewähltem Kind AUFTRAG über `Auftrag.Bearbeiter` (Mitarbeiter hat keine Navigation zu den Aufträgen) – Info-Zeile über dem Code, `Projection(AppDbContext db)` mit `using FerretSharp.SampleModel.Data;` in beiden Formen; ohne LinqKit in der LINQ-Konsole ausgeführt: 40 Zeilen wie die Vorschau aus dem SQL, Log ohne Warnungen.

## Offen

- Die LinqKit-Form läuft in keinem Test in einer echten Konsole (kein LinqKit im Beispielprojekt).
