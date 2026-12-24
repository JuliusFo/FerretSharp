# Audit-Vorlagen (WP-26)

Zu einer Tabelle (der **Basistabelle**) legt FerretSharp eine **Audit-Tabelle** und einen **Trigger** an, der jede Änderung dorthin schreibt. Wie beide aussehen, steht in einer **Vorlage**: einer SQL-Datei mit Anweisungszeilen. FerretSharp bringt eine Standardvorlage mit (unten); eine eigene Vorlage (z. B. aus dem Repo der Firma) ersetzt sie.

Code: `src/FerretSharp.Core/Audit/` (`AuditTemplates.Parse`, `AuditTemplate.NamesFor`/`TableFor`/`TriggerFor`), Typwissen in `Schema/OracleTypes` (`TryParse`, `IsComparable`, `IsLong`, `FitOf`), Texte in `Resources/AuditText.resx`. Entscheidungen des Nutzers: `docs/work-packages/wp-26-history-tables.md`, `docs/work-packages/wp-51-audit-template-per-group.md`, Trigger über den Schemaweg: ADR 0021.

## Welche Vorlage gilt (WP-51)

Jede Gruppe von Systemen hat ihre eigene Vorlage. `AuditTemplateSource.For(profile)` nimmt die erste, die gesetzt ist:

1. die Vorlage der Verbindung (`ConnectionProfile.AuditTemplatePath`, im Verbindungsdialog; ein lokaler Pfad wie der Skriptordner, Import und Export nehmen ihn nur auf Wunsch mit),
2. die Vorlage ihrer Gruppe (`AppSettings.AuditTemplateGroups`, Gruppenname → Datei; Gruppen wie in der Verbindungsliste ohne Leerraum und Groß-/Kleinschreibung verglichen),
3. die Vorlage der Einstellungen (`AppSettings.AuditTemplatePath`),
4. die eingebaute.

Eine gesetzte Datei, die fehlt oder Fehler hat, wird gemeldet, nicht übersprungen: Die nächste Vorlage gehört womöglich zu einem anderen System. Ein Eintrag einer Gruppe, die keine Verbindung mehr hat (von Hand umbenannt), bleibt stehen und ist in den Einstellungen als solcher markiert, bis er entfernt wird. „Umbenennen…“ im Menü der Gruppe (WP-66) nimmt den Eintrag mit; beim Zusammenlegen mit einer Gruppe, die selbst eine Vorlage hat, behält das Ziel seine, und der Dialog nennt die entfallende. Designer, Audit-Zeile und `AuditStatus.IsAuditTable` fragen mit der Verbindung des Tabs; der Tooltip der Audit-Zeile nennt die Vorlage und woher sie kommt.

## Beispiel

Das Muster aus der Firma des Nutzers (mit neutralen Namen; ein Testfall in `AuditTemplateTests`):

```sql
-- @audit-table   AUDIT_{table}
-- @trigger       {table}_AUDIT
-- @table-comment Changes to {table}

-- @columns
AUDIT_ID    NUMBER(12)   NOT NULL  -- Running number (AUDIT_ID_SEQ)
AUDIT_USER  VARCHAR2(30) NOT NULL  -- Client identifier, else database user
AUDIT_TRANS CHAR(1)      NOT NULL  -- I = insert, U = update, D = delete
AUDIT_TIME  DATE         NOT NULL  -- Time of the change
AUDIT_SID   NUMBER(9)    NOT NULL  -- Session
-- @base-columns as-base

-- @trigger-source
CREATE OR REPLACE TRIGGER {trigger}
AFTER DELETE OR INSERT OR UPDATE ON {table}
FOR EACH ROW
DECLARE
  audit_trans CHAR(1);
BEGIN
  IF DELETING THEN
    INSERT INTO {audit_table} (AUDIT_ID, AUDIT_USER, AUDIT_TRANS, AUDIT_TIME, AUDIT_SID{each}, {column}{end})
    VALUES (AUDIT_ID_SEQ.NEXTVAL, SUBSTR(NVL(SYS_CONTEXT('USERENV','CLIENT_IDENTIFIER'), USER), 1, 30),
            'D', SYSDATE, USERENV('sessionid'){each}, :old.{column}{end});
  ELSE
    IF INSERTING THEN audit_trans := 'I';
    ELSIF {each comparable sep="\n       OR "}:new.{column} <> :old.{column} OR (:new.{column} IS NULL AND :old.{column} IS NOT NULL) OR (:new.{column} IS NOT NULL AND :old.{column} IS NULL){end}
    THEN audit_trans := 'U';
    ELSE RETURN;
    END IF;
    INSERT INTO {audit_table} (AUDIT_ID, AUDIT_USER, AUDIT_TRANS, AUDIT_TIME, AUDIT_SID{each}, {column}{end})
    VALUES (AUDIT_ID_SEQ.NEXTVAL, SUBSTR(NVL(SYS_CONTEXT('USERENV','CLIENT_IDENTIFIER'), USER), 1, 30),
            audit_trans, SYSDATE, USERENV('sessionid'){each}, :new.{column}{end});
  END IF;
END;
```

Für die Tabelle `APP.KUNDE` mit den Spalten `KUNDE_ID`, `NAME`, `NOTIZ` (CLOB) und `"Bemerkung"` wird daraus die Tabelle `APP.AUDIT_KUNDE` (fünf eigene Spalten, dann die vier der Basistabelle) und der Trigger `APP.KUNDE_AUDIT`:

```sql
CREATE OR REPLACE TRIGGER APP.KUNDE_AUDIT
AFTER DELETE OR INSERT OR UPDATE ON APP.KUNDE
…
    INSERT INTO APP.AUDIT_KUNDE (AUDIT_ID, AUDIT_USER, AUDIT_TRANS, AUDIT_TIME, AUDIT_SID, KUNDE_ID, NAME, NOTIZ, "Bemerkung")
…
    ELSIF :new.KUNDE_ID <> :old.KUNDE_ID OR (…) OR (…)
       OR :new.NAME <> :old.NAME OR (…) OR (…)
       OR :new."Bemerkung" <> :old."Bemerkung" OR (…) OR (…)
…
```

## Aufbau

Eine Vorlage ist eine Textdatei in UTF-8 (auch UTF-16 mit BOM), höchstens 256 KB; eine Datei in einer anderen Kodierung wird abgelehnt, statt Umlaute als `�` in die Datenbank zu schreiben (R19). **Anweisungen** sind Kommentarzeilen der Form `-- @name wert`; sie teilen die Datei in Abschnitte. Leere Zeilen und andere Kommentarzeilen (`-- …`) außerhalb des Trigger-Quelltexts zählen nicht; jede andere Zeile außerhalb eines Abschnitts ist ein Fehler.

| Anweisung | Pflicht | Inhalt |
|---|---|---|
| `-- @audit-table NAME` | ja | Name der Audit-Tabelle; Platzhalter `{table}`, `{owner}` |
| `-- @trigger NAME` | ja | Name des Triggers; Platzhalter `{table}`, `{owner}`, `{audit_table}` |
| `-- @table-comment TEXT` | nein | Kommentar der Audit-Tabelle; Platzhalter `{table}`, `{owner}`, `{audit_table}`, `{trigger}`. Ohne die Anweisung bekommt die Tabelle keinen Kommentar. |
| `-- @columns` | nein | Beginn der eigenen Spalten der Audit-Tabelle (eine je Zeile, bis zur nächsten Anweisung) |
| `-- @base-columns as-base` bzw. `nullable` | ja | Stelle der Basisspalten zwischen den eigenen Spalten: Spalten davor stehen vor, Spalten danach hinter ihnen. `as-base` übernimmt NOT NULL der Basisspalte, `nullable` macht alle Basisspalten nullable (außer Spalten eines Primärschlüssels, den die Audit-Tabelle selbst hat: ORA-01451). Nach der Anweisung können weitere Spaltenzeilen folgen. |
| `-- @version-order SPALTE` | nein | Eigene Spalte, nach der die Versionen eines Datensatzes laufen, älteste zuerst (z. B. die laufende Nummer `AUDIT_ID`); vergleichbarer Typ, kein LOB, NOT NULL oder Identity (eine Version ohne Wert ließe sich nicht einordnen). Ohne die Anweisung hebt das Grid keine Änderungen hervor (WP-63, unten). |
| `-- @action SPALTE insert=I update=U delete=D` | nein | Eigene Spalte, die sagt, was eine Audit-Zeile aufgezeichnet hat, und ihre Werte (mindestens einer; Text ohne Leerzeichen, verglichen ohne die Füllzeichen von `CHAR`). Das Grid markiert Insert- und Delete-Zeilen (WP-63). |
| `-- @trigger-source` | ja | Der Rest der Datei ist der Trigger: `CREATE [OR REPLACE] TRIGGER …` bis `END;`. Leerzeilen am Anfang und Ende und eine abschließende `/`-Zeile fallen weg. Muss deshalb der letzte Abschnitt sein. |

Jede Anweisung darf nur einmal vorkommen.

### Namen

In `@audit-table`, `@trigger` und `@table-comment` werden Platzhalter zum **Namen aus dem Dictionary**, ohne Anführungszeichen: Für die Tabelle `Kunde` (gemischt geschrieben) ergibt `AUDIT_{table}` den Namen `AUDIT_Kunde`. Audit-Tabelle und Trigger liegen immer im Schema der Basistabelle. Ein Name, der leer ist, doppelte Anführungszeichen oder ein Steuerzeichen (Zeilenumbruch) enthält, länger als 128 Byte (UTF-8) ist oder die Basistabelle selbst wäre, ist ein **Problem** dieser Tabelle (`AuditNames.Problems`), kein Fehler der Vorlage.

### Eigene Spalten

```
NAME TYP [GENERATED [ALWAYS | BY DEFAULT [ON NULL]] AS IDENTITY | DEFAULT [ON NULL] ausdruck] [NOT NULL | NULL] [-- Kommentar]
```

- Der Name gilt wie in SQL: ungequotet großgeschrieben (`audit_id` → `AUDIT_ID`), in `"…"` exakt.
- Typen wie in DDL (`OracleTypes.TryParse`): `NUMBER`, `NUMBER(12)`, `NUMBER(12,2)`, `NUMBER(*,2)`, `INTEGER`/`INT`/`SMALLINT`, `FLOAT[(n)]`, `BINARY_FLOAT`, `BINARY_DOUBLE`, `VARCHAR2(30)`, `VARCHAR2(30 CHAR)`, `VARCHAR(n)`, `CHAR[(n [BYTE|CHAR])]`, `NVARCHAR2(n)`, `NCHAR[(n)]`, `RAW(n)`, `DATE`, `TIMESTAMP[(n)] [WITH [LOCAL] TIME ZONE]`, `INTERVAL YEAR[(n)] TO MONTH`, `INTERVAL DAY[(n)] TO SECOND[(n)]`, `CLOB`, `NCLOB`, `BLOB`, `BFILE`, `LONG`, `LONG RAW`, `ROWID`, `XMLTYPE`, `JSON`, `BOOLEAN`. Groß-/Kleinschreibung und Leerzeichen sind egal. `VARCHAR2(30)` zählt Bytes und wird als `VARCHAR2(30 BYTE)` angelegt – die `NLS_LENGTH_SEMANTICS` der Session entscheidet nicht.
- Identity: `GENERATED ALWAYS AS IDENTITY`, `GENERATED AS IDENTITY` und `GENERATED BY DEFAULT [ON NULL] AS IDENTITY` werden gelesen; FerretSharp legt Identity-Spalten wie überall (`OracleDdl`) als `BY DEFAULT` an – `ColumnInfo` kennt den Unterschied nicht. Für einen Trigger, der die Spalte weglässt, ist das gleich. Identity-Spalten sind NOT NULL.
- `DEFAULT ausdruck` reicht bis zu einem abschließenden `NOT NULL`/`NULL` bzw. bis zum Kommentar; der Ausdruck muss in ein Statement passen (kein `;`, keine Bind-Variable, passende Klammern).
- Der Kommentar hinter `--` wird zum Spaltenkommentar.

### Basisspalten

Die Spalten der Basistabelle kommen in ihrer Reihenfolge an die Stelle von `@base-columns`. Eine Kopie behält Name, Typ und Kommentar (Spaltenkommentare der Basistabelle werden immer übernommen); NOT NULL nur mit `as-base`.

- **Kein Default, keine Identity:** Eine Audit-Zeile ist eine Kopie, keine neue Zeile.
- **Virtuelle Spalten** werden normale Spalten ihres Typs (ohne Ausdruck): Der Trigger speichert den Wert, den sie zum Zeitpunkt der Änderung hatten – so bleibt er erhalten, auch wenn sich der Ausdruck später ändert.
- **`LONG` und `LONG RAW`** fehlen in der Audit-Tabelle und in allen Schleifen des Triggers, mit Warnung: Oracle bietet in Triggern kein `:new`/`:old` dafür (ORA-04093).
- Heißt eine Basisspalte wie eine eigene Spalte der Vorlage, ist das ein Problem dieser Tabelle (`AuditTableShape.Problems`).

### Trigger-Quelltext

Platzhalter:

| Platzhalter | Wird zu |
|---|---|
| `{table}` | Basistabelle mit Schema, z. B. `APP.KUNDE` |
| `{audit_table}` | Audit-Tabelle mit Schema, z. B. `APP.AUDIT_KUNDE` |
| `{trigger}` | Trigger mit Schema, z. B. `APP.KUNDE_AUDIT` |
| `{owner}` | Schema, z. B. `APP` |
| `{table_name}` | Name der Basistabelle für ein String-Literal, ohne Schema, `'` verdoppelt, z. B. `VALUES ('{table_name}', …)` (R19) |
| `{column}` | (nur in einer Schleife) Name der Basisspalte, z. B. `KUNDE_ID` |
| `{type}` | (nur in einer Schleife) Typ der Basisspalte wie in DDL, z. B. `VARCHAR2(80 BYTE)` |
| `{name}` | (nur in einer Schleife) Name der Basisspalte für ein String-Literal, `'` verdoppelt, z. B. `UPDATING('{name}')` |

- Namen werden als **Bezeichner** geschrieben: ungequotet, wenn Oracle sie so liest (Großbuchstaben, Ziffern, `_ $ #`, beginnt mit einem Buchstaben, kein reserviertes Wort von SQL oder PL/SQL), sonst exakt gequotet: `"Bemerkung"`, `"DATE"`, `"END"` (`OracleIdentifier.QuoteIfNeeded`).
- `{table}`, `{audit_table}` und `{trigger}` stehen **mit Schema**: Ein ungequalifizierter Name im Kopf des Triggers (`CREATE TRIGGER x … ON t`) gälte im aktuellen Schema der Session, und das ist nicht immer das der Basistabelle. Im Rumpf löst Oracle Namen ohnehin im Schema des Triggers auf (eine Sequence wie `AUDIT_ID_SEQ` braucht deshalb kein Schema).
- `{{` und `}}` schreiben eine geschweifte Klammer (`REGEXP_LIKE(x, '^[0-9]{{2}}$')`). Eine einzelne `{` oder `}` ist ein Fehler.

**Spaltenschleife:** `{each}…{end}` wiederholt den Text dazwischen für jede Basisspalte (außer LONG), darin gelten `{column}`, `{type}` und `{name}`. Optionen hinter `each`:

- `sep="…"`: Text zwischen zwei Wiederholungen (nicht vor der ersten, nicht nach der letzten). Escapes wie in C#: `\n`, `\t`, `\"`, `\\`. Ohne `sep` wird nur der Text wiederholt – `{each}, {column}{end}` schreibt vor jede Spalte ein Komma.
- `comparable`: nur Spalten, die sich mit `<>` vergleichen lassen (`OracleTypes.IsComparable`): Text-, Zahl-, Datums-, Timestamp- und Intervalltypen, `RAW`, `ROWID`, `BOOLEAN`. Zeiten mit Zeitzone nur, wenn die Vorlage keine `incomparable`-Schleife hat – sonst stehen sie dort (`<>` hält zwei Zonen desselben Zeitpunkts für gleich; R19). Nicht: LOBs und `BFILE`, `XMLTYPE`, `JSON`, `VECTOR`, Objekttypen. Lässt eine solche Schleife Spalten aus und hat die Vorlage keine `incomparable`-Schleife, warnt FerretSharp (eine Änderung nur in diesen Spalten erkennt der Vergleich nicht).
- `incomparable`: genau die übrigen Spalten (LOBs, Zeiten mit Zeitzone …). Ihre Änderung zeigt `UPDATING('{name}')`: wahr, wenn das UPDATE die Spalte setzt – auch auf denselben Wert (Integrationstest gegen Oracle 23, auch mit gemischter Schreibweise wie `"Anhang"`). Die Standardvorlage schreibt die Bedingung deshalb so, dass sie für jede Spaltenmischung gültig bleibt:

  ```sql
  ELSIF FALSE{each comparable}
     OR (:new.{column} <> :old.{column} OR …){end}{each incomparable}
     OR UPDATING('{name}'){end}
  ```

- `text`: nur Textspalten bis 4000 (`CHAR`, `VARCHAR2`, `NCHAR`, `NVARCHAR2`; `NLSSORT` gibt höchstens 32 767 Byte zurück), für Vergleiche, die nur dort gelten (R19). Die Standardvorlage prüft damit zusätzlich byteweise – unter `NLS_COMP=LINGUISTIC` ist `'a' <> 'A'` falsch:

  ```sql
  {each text}
     OR NLSSORT(:new.{column}, 'NLS_SORT=BINARY') <> NLSSORT(:old.{column}, 'NLS_SORT=BINARY'){end}
  ```

Mehrere davon in einer Schleife gehen nicht. Schleifen lassen sich nicht schachteln. Eine Schleife ohne Spalten (z. B. `comparable` bei einer Tabelle nur aus LOBs) ergibt eine Warnung – außer bei `incomparable`, wo das der Normalfall ist.

`AuditTrigger.Columns` nennt die Basisspalten, die in den Schleifen vorkommen – das, was `ALL_TRIGGER_COLS` für einen aktuellen Trigger zeigt.

**Der Kopf des Triggers** (R19, Entscheidung des Nutzers 2026-12-24): `ENABLE` oder `DISABLE` darin ist ein Fehler der Vorlage – FerretSharp legt den Trigger ausgeschaltet an und schaltet ihn erst ein, wenn er kompiliert hat. Ebenso eine feste Tabelle hinter `ON` statt `{table}`. Tabellen und Spalten, die `ENABLE` heißen, stören nicht. `REFERENCING NEW AS n` wird gelesen: Die Spalten des Triggers kommen aus dem fertigen Text.

### Fehler, Probleme, Warnungen

- **Fehler der Vorlage** (`AuditTemplateException.Errors`, mit Zeile): unbekannte oder doppelte Anweisung, fehlende Pflichtanweisung (Zeile 0), Text außerhalb eines Abschnitts, unverständliche Spaltenzeile oder unbekannter Typ, doppelte Spalte, unbekannter Platzhalter oder Platzhalter an der falschen Stelle, unbekannte Option, falsches Escape, `{each}` ohne `{end}` und umgekehrt, geschachtelte Schleife, einzelne Klammer. `AuditTemplates.Parse` meldet alle auf einmal, nach 50 hört es auf.
- **Probleme** (`Problems` von `AuditNames`, `AuditTableShape`, `AuditTrigger`): Die Vorlage passt nicht zu dieser Tabelle (Name zu lang, Spalte doppelt, ein `'` im Tabellennamen, den die Vorlage ohne `{table_name}` in ein Literal setzt). So nicht anlegen.
- **Warnungen** (`Warnings`): LONG-Spalten fehlen, eine `comparable`-Schleife lässt Spalten aus, eine Schleife hat keine Spalten.

### Abgleich (`AuditPlanner`)

`AuditLoader.LoadAsync` liest, was das Schema hat (Audit-Tabelle nach dem Namen der Vorlage – nur eine Tabelle zählt –, ihr Kommentar, der Trigger mit Status, Tabelle und `ALL_TRIGGER_COLS`). `AuditPlanner.Plan` macht daraus über den Schreiber des Designers (`TableDesign`) einen `DesignPlan`:

- Keine Audit-Tabelle: `CREATE TABLE` mit Kommentaren, danach der Trigger.
- Vorhandene Audit-Tabelle (Entscheidungen des Nutzers 2026-10-12): Spalten, die die Tabelle nicht mehr hat, **bleiben** und werden nullable; Typen werden nur **größer** (sonst eine Warnung); Kommentare folgen der Tabelle; Umbenennungen aus dem Designer werden übernommen; neue Spalten kommen ans Ende, in einer Audit-Tabelle mit (oder unbekannt vielen) Zeilen nullable (ORA-01758).
- Typen vorhandener Audit-Spalten (WP-51): Der Trigger schreibt per INSERT, nicht per MODIFY – maßgeblich ist `OracleTypes.FitOf` (Spalte, Wert). Datums- und Zeittypen nehmen einander immer an (Oracle wandelt um), vollständig, wenn die Spalte mindestens so viele Sekundenbruchteile und so viel Zeitzone hat (keine < lokal < mit Zeitzone; DATE hat beides nicht). Daraus:
  - Die Spalte nimmt die Werte vollständig an: bleibt. Ist es eine **eigene Spalte der Vorlage** und die Audit-Spalte breiter (z. B. `TIMESTAMP(6) WITH TIME ZONE` gegen `DATE` in der Vorlage), gibt es eine Warnung: Die Audit-Tabelle stammt vermutlich aus einer anderen Vorlage, der neue Trigger schriebe nur noch die schmaleren Werte.
  - Verbreitern geht per MODIFY mit Daten: wird verbreitert (DATE → TIMESTAMP, länger, mehr Stellen).
  - Nur mit Verlust (Sekundenbruchteile, Zeitzone, z. B. eine DATE-Spalte für `TIMESTAMP WITH TIME ZONE`): Warnung, die Spalte bleibt (MODIFY bräuchte eine leere Spalte – Entscheidung des Nutzers 2026-10-17).
  - Text, der kürzer ist, als die Werte sein können (`ValueFit.Partial`): wird auf eine Länge verbreitert, die beides hält – die größere, in Zeichen, wenn eine der beiden Zeichen zählt (`VARCHAR2(30)` für `VARCHAR2(10 CHAR)` → `VARCHAR2(30 CHAR)`; `OracleTypes.Widened`, per MODIFY mit Daten; Entscheidung des Nutzers 2026-10-26). Nur wo das nicht geht (ein festes `CHAR` über 2000), ein Problem: Ein längerer Wert ließe seine DML scheitern. Eine BYTE-Spalte mit mindestens 4 Byte je Zeichen nimmt die Werte einer CHAR-Spalte vollständig auf (`VARCHAR2(40)` für `VARCHAR2(10 CHAR)`: so viel braucht AL32UTF8 höchstens, der Zeichensatz der Datenbank wird nicht gelesen).
  - Gar nicht (andere Typfamilie): ein Problem, der Trigger ließe jede DML scheitern.
  - Nachkommastellen, die nicht passen, rundet Oracle nur (`NUMBER(10)` für `NUMBER(10,2)`): wird verbreitert, sonst eine Warnung, kein Problem (R19).
  - Der Trigger lässt eine NOT-NULL-Spalte aus, die niemand füllt (die Audit-Tabelle stammt aus einer Vorlage mit Sequence, jetzt gilt eine mit Identity), oder er schreibt eine virtuelle bzw. `GENERATED ALWAYS`-Spalte: ein Problem, jede DML der Basistabelle scheiterte (ORA-01400, ORA-54013; R19). Fehlt nur der Default der Vorlage, setzt ihn der Abgleich.
  - Werte, die beschnitten ankommen, nennt auch die Audit-Zeile („ZEIT kommt gekürzt an“, `AuditStatus.Losses`), auch wenn sonst alles aktuell ist.
  - Jede Meldung sagt, ob der verglichene Typ aus der **Vorlage** oder aus der **Tabelle** kommt. Der Planer liefert die Fälle auch als Daten (`AuditColumnIssue`, `AuditPlanner.Review`): Die Audit-Zeile über den Spalten zählt sie und listet sie unter „Details“ mit dem Rat einmal; fehlende Spalten nennt sie bis drei, mehr zählt sie (`AuditStatus.MissingColumns`/`ColumnIssues`). Ebenso zählt und listet sie, was der Abgleich ohne Verlust ändert – Typen, die wachsen, NOT NULL, das wegfällt, Kommentare (`AuditChange`, `AuditStatus.Changes`).
- Trigger: neu geschrieben, wenn er fehlt, ungültig ist, andere Spalten benutzt als die Vorlage, die Audit-Tabelle neue Spalten bekommt oder ausdrücklich gewünscht (Vorlage geändert). Ein gleichnamiger Trigger auf einer anderen Tabelle ist ein Problem. Ein aktueller, aber ausgeschalteter Trigger wird nur gemeldet. Darf der User Gültigkeit und Spalten nicht sehen (nur SELECT-Rechte), steht „Zustand nicht sichtbar“ statt „fehlt“ (`AuditTriggerState.StateHidden`, R19). Eine Umbenennung in der Basistabelle benennt nur Kopien von Basisspalten um, nie eine eigene Spalte der Vorlage.
- `AuditPlanner.Combine` hängt den Plan an den des Designers: ein Skript, die Audit-Tabelle vor der Basistabelle (bricht der Lauf dazwischen ab, nimmt sie schon die längeren Werte; R19), der Trigger zuletzt. Ob der Haken dafür im Designer gesetzt startet, sagt `AuditDesignRules.AuditAtStart`: an bei vorhandener Audit-Tabelle, außer die Einstellung „Audit im Designer abgleichen“ ist aus (`AppSettings.SyncAuditInDesigner`), und immer an, wenn der Designer aus der Audit-Zeile geöffnet wurde. Ist „Audit-Tabellen anlegen“ aus (`AppSettings.CreateAuditTables`), nimmt der Haken nur bei vorhandener Audit-Tabelle teil (`AuditDesignRules.CanAudit`): Bei einer Tabelle ohne Audit-Tabelle und einer neuen Tabelle ist er gesperrt, und die Audit-Zeile bietet „Audit anlegen…“ nicht an – auch nicht „Abgleichen“, wenn nur der Trigger da ist und die Audit-Tabelle fehlt (`AuditStatus.TableMissing`, `AuditStatusSummary.CanSync`): Dort steht „Anlegen ausgeschaltet“. Lässt sich der Audit-Zustand nicht lesen (Verbindung weg) oder wird die Vorlage erst lesbar, nachdem der Designer offen ist, nimmt der Haken nicht teil und startet erst nach dem Lesen (`AuditDesignRules.HasAuditTable` null, `AuditRead`; Reiter „Audit“ mit „Neu laden“ und gelbem Punkt, Warnung im Designer). Während des Lesens zeigt der Designer kein Skript.

Texte: `AuditText.resx` (Englisch) und `AuditText.de.resx`.

## Die Audit-Tabelle im Grid (WP-63, ADR 0036)

Welche Tabelle die Audit-Tabelle welcher ist, sagt die Namensregel der Vorlage der Verbindung (`SchemaCache.AuditBaseOf`, über `UseAuditTemplate`): nur Tabellen (keine Views, keine Synonyme); eine Audit-Tabelle einer Audit-Tabelle und ein Name, den zwei Tabellen teilen würden (Vorlage ohne `{table}`), zählen nicht.

- **Beziehungen nur ausgehend:** `LinksOf(audit)` (die Lesewege; `OutgoingOf` bleibt die Sicht der Datenbank) gibt die ausgehenden Beziehungen der Basistabelle auf den Kopien ihrer Spalten (`ForeignKeyInfo.Audit = Copied`; eine Beziehung der Basistabelle auf sich selbst zeigt weiter auf die Basistabelle) und eine zum **Hauptdatensatz** über den Primärschlüssel der Basistabelle (`Audit = BaseRow`, im Sprungmenü „Hauptdatensatz“). FK-Sprünge, Badges und Namen neben FK-Werten folgen daraus. Eingehend nichts: `IncomingOf`, `ForeignKeys`, die Diagramme und das Kopieren kennen sie nicht; Spalten-, Constraint- und Index-Ansicht und der Entity-Code zeigen nur, was die Datenbank hat. Die Vorlage liest der Schema-Cache beim Laden und wenn ein Tab ab der ersten Zeile liest (F5): Eine geänderte Vorlage oder Einstellung gilt ab dann.
- **C#-Namen und Enums** der Basis-Entity für gleichnamige Spalten (`TablePresentation.Create(…, columnsOf)`); die Audit-Tabelle ist selbst keine Entity: kein LINQ-Filter, kein HasData, keine Objekte.
- **Hervorhebung** (Einstellung „Änderungen in Audit-Tabellen hervorheben“, Standard an): Mit `@version-order` fragt das Grid nach jedem Block (`IDataAccess.ReadAuditChangesAsync`, `QueryBuilder.BuildAuditChanges`), welche Werte sich gegenüber der Vorversion desselben Basisschlüssels geändert haben, und tönt diese Zellen. Die Vorversion wird vor dem Filter des Grids bestimmt, die Sortierung des Grids spielt keine Rolle. Verglichen werden die Kopien der Basisspalten mit vergleichbarem Typ (wie `{each comparable}`), nicht LOBs, nicht der Schlüssel, NULL gegen NULL gilt als gleich. Die erste Version eines Datensatzes hat nichts zu vergleichen. Mit `@action` tönt das Grid Insert-Zeilen grün und Delete-Zeilen rot – ein Delete schreibt `:old`, seine Werte gleichen meist der Vorversion.
- Die Reihenfolge der Versionen kommt nur aus `@version-order`: Auf RAC vergibt eine Identity oder Sequence mit Cache die Nummern je Instanz, dann kann sie gegen die Zeit laufen (nicht gemessen) – dort eine Sequence mit `ORDER` nehmen. Ein Basisschlüssel mit `TIMESTAMP(8)` oder `(9)` bekommt keine Hervorhebung (Nanosekunden, die .NET nicht hält).
- Ohne Primärschlüssel der Basistabelle: kein Hauptdatensatz, keine Hervorhebung (die Beziehungen der Basistabelle kommen trotzdem). Ohne Index auf den Schlüsselspalten in der Audit-Tabelle liest jede Abfrage die ganze Audit-Tabelle – bei sehr großen dann die Einstellung ausschalten. Eine gescheiterte Abfrage oder eine über der Zeitgrenze schaltet die Hervorhebung im Tab ab (mit Meldung), bis sich Vorlage, Einstellung oder Schema ändert – nicht nur bis zum nächsten Filter (R19, Entscheidung des Nutzers 2026-12-24).

## Standardvorlage

`src/FerretSharp.Core/Audit/DefaultAuditTemplate.sql` (eingebettete Ressource, `AuditTemplates.DefaultText`/`Default`). Gleiches Muster wie oben, aber ohne Sequence:

- Audit-Tabelle `AUDIT_<TABELLE>`, Trigger `<TABELLE>_AUDIT`, Tabellenkommentar „Changes to <TABELLE>, written by trigger <TRIGGER>“.
- `AUDIT_ID NUMBER GENERATED BY DEFAULT AS IDENTITY` (ab 12c, keine Sequence nötig; die INSERTs des Triggers lassen die Spalte weg).
- `AUDIT_USER VARCHAR2(64)`: `SUBSTRB(NVL(SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER'), USER), 1, 64)` – `SUBSTRB`, weil die Spalte Bytes zählt.
- `AUDIT_TRANS CHAR(1)` (I/U/D), `AUDIT_TIME DATE` (`SYSDATE`), `AUDIT_SID NUMBER` (`SYS_CONTEXT('USERENV', 'SESSIONID')`).
- Basisspalten `nullable`: Gelöschte Basisspalten bleiben in der Audit-Tabelle (Entscheidung des Nutzers) und müssen danach NULL aufnehmen können; neue Spalten in einer gefüllten Audit-Tabelle sind ohnehin nullable (ORA-01758).
- Ein UPDATE, das keinen Wert ändert, schreibt keine Zeile (NULL-sicherer Vergleich je Spalte, Text zusätzlich byteweise). LOBs und Zeiten mit Zeitzone gelten als geändert, wenn das UPDATE sie setzt: `<>` hält zwei Zonen desselben Zeitpunkts für gleich (R19, Entscheidung des Nutzers 2026-12-24). Trigger aus der Zeit davor bleiben, bis sie neu geschrieben werden, und gelten nicht als veraltet.
- Der Trigger schreibt jede Basisspalte in eine eigene Zeile, in der Spaltenliste und in VALUES (Entscheidung des Nutzers 2026-12-15, auf Hinweis eines Kollegen): Der Text im `{each}` beginnt mit Komma und Zeilenumbruch (`{each},⏎      {column}{end}`), ohne `sep`. Die Einrückung ist fest, weil `{audit_table}` je Tabelle anders lang ist. Vorhandene Trigger behalten ihre Form, bis sie neu geschrieben werden; der Abgleich vergleicht den Trigger nicht als Text.
- Kommentar von `AUDIT_ID`: „Sequence number of the audit row“ (Entscheidung des Nutzers 2026-12-15; bis 3.80.0 „Running number of the audit row“ – „running“ meint im Englischen eher „in Bewegung“). Nicht „consecutive“: Identity und Sequence haben Lücken (Cache, Rollback).
- Frühere Kommentare (`AuditTemplate.FormerComments`, nur die eingebaute Vorlage): Eine Audit-Tabelle, deren eigene Spalte noch einen früheren Kommentar der eingebauten Vorlage hat, gilt als aktuell, und der Abgleich lässt ihn stehen (Entscheidung des Nutzers 2026-12-15). Sonst würde ein neuer Wortlaut jede damit angelegte Audit-Tabelle als veraltet markieren, auf Prod bis zum Entsperren. Neue Audit-Tabellen bekommen den neuen Kommentar; eine eigene Vorlage duldet die früheren Kommentare nicht.

Die Kommentare der Standardvorlage sind englisch und werden nicht übersetzt: Sie landen als `COMMENT ON` in der Datenbank und dürfen nicht von der UI-Sprache dessen abhängen, der die Tabelle anlegt (sonst zeigte das Abgleichen Unterschiede je nach Sprache).
