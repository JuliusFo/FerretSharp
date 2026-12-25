# R23 Fehler, Tests und Doku nach dem Tiefen-Review der Eingaben von außen
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-outside-input.md`) in **einem** Paket. Sechster Teil des Nachtlaufs vom 2026-12-25 (Auftrag: `fix-flaky-tests.md`); der Nutzer hat vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Branch `wp/r23-review-outside-input`, enthält den Code von R21 und R22. Umgesetzt von drei Agenten in getrennten Arbeitsbäumen (Agenten, Links, Import), danach zusammengeführt.

## Agenten
**Lesesperre (OA1)**
- Die Lücke selbst ist in `fix-backlog-core.md` behoben, dort steht auch die Regel für SQL von Agenten (`AgentSql`).
- Neu: Der Tokenizer liest vollbreite Zeichen und Präfixe am Anfang eines Tokens wie Oracle. Damit stimmen auch Maskierung, Binds und die Einordnung von DDL.
- Neu: `EXTERNAL` zusammen mit `DIRECTORY`, `LOCATION`, `ACCESS` oder `MODIFY` lehnt `AgentSql` ab. Eine External Table in der Abfrage schreibt mit Rechten auf ein Directory Logdateien auf dem Server.

**SQL im Literal (OA2):** galt zuerst als widerlegt, ist aber bestätigt und in PR 3 (`fix/backlog-core`) behoben, siehe „Messungen“ und „Nachtrag“.

**Während ein Aufruf läuft (OA3, OA5, OA10)**
- `AgentToolbox.StillReleased` vergleicht nach jedem Lesen mit dem jetzigen Profil: Verbindung zu, niedrigere Freigabe, neu Prod oder ein neues Muster heißt, dass der Agent nichts bekommt. Vor einem Statement, das gewartet hat, wird ebenso gefragt.
- `MessageLimitStream` beendet eine Sitzung bei einer Nachricht über 8 MB, höchstens 16 Aufrufe warten.
- Dock und Statusleiste rendern je Schwall von Aufrufen einmal.

**Was der Nutzer beurteilt (OA6, OA7, OA12)**
- `VisibleText.IsHidden` und `Escaped` sind die gemeinsame Stelle für Zeichen, die niemand sieht.
- Der Vorschlagsdialog zeigt den Schlüssel je Spalte und zählt die Änderungen je Art. Der Hinweis zu SQL im Editor zählt die Statements.

**Sonst:** OA4, OA8 und OA11 wie im Review; `list_scripts` kürzt Beschreibungen auf 1.000 Zeichen.

## Links
- **Warten auf das C#-Modell (OL1):** `ClrModelManager.IsPending` und `WhenLoadedAsync`, `TableTab.WaitsForModel`. Das gilt für jeden Tab von außen, auch den eines Agenten. Bis zum Ende des Wartens gibt es kein Grid und damit keine Abfrage ohne Filter.
- **Frage vor dem Öffnen (OL2, OL4, OL5, OL8, OL11):** Der Dialog liegt oben, warnt auch bei mehreren Namenstreffern und bei einer unlesbaren Adresse, zeigt unsichtbare Zeichen in Werten (`[U+200B]`, `↵`, `␣`) und nennt die FK-Spalten einer Beziehung.
- **Kopieren (OL3, OL6, OL9):** Hinweise auf fehlende Zeilen und auf einen langen Link (`TableLink.LongLength`, auch in `pages/open/index.html`); Zeilen gehen mit ihrem gelesenen Schlüssel hinein.
- **Registrierung (OL10):** „Entfernen“ lässt unter dem Schlüssel `ferretsharp` den Wert `RemovedByUser` zurück, der Update-Hook registriert dann nicht. Registrieren und Deinstallieren räumen ihn weg.
- **IPv6 (OL7):** `OracleAddress.Parse` liest die Adresse in eckigen Klammern; das wirkt auch auf die Zuordnung einer App zur Verbindung.

## Import und Dateien anderer
- **Speichern (OI1):** `ConnectionManager.SaveManyAsync(Func…)` baut die Profile im Schreibvorgang. `ConnectionImportPlan.Renewed` überträgt die bisherigen Entscheidungen auf den neuen Stand, `MeansTheSameAs` entscheidet, ob er noch derselbe ist. `CodeSolution` und `ScriptFolder` speichert die App im Hintergrund, sie zählen nicht als Änderung.
- **Vorschau (OI3, OI4, OI9–OI12):** zeigt, was gespeichert wird, und nichts, was nach etwas anderem aussieht.
- **Beschädigte Dateien (OI6, OI10):** kosten den Wert oder das Projekt, nicht den Import. Ist kein DBeaver-Projekt lesbar, bleibt es bei der Ablehnung (A45, Review 3.31.0).
- **Wer ist wer (OI5, OI13):** User und Alias mit unsichtbaren Zeichen und Logins wie `name/passwort` werden abgelehnt; gleicher User über `OracleIdentifier.Normalize`.
- **Grenzen (OI7, OI8, OI14):** `ScriptHeader`, `ImportLimits`, `DisplayColumns`.
- **Build-Konfiguration (OI2, in R21 behoben):** Seit OI10 prüft die Vorschau Pfade und Konfiguration erst, wenn „Pfade übernehmen“ angehakt ist. Der Satz „auch ohne den Haken“ im Protokoll von R21 (MG-1) gilt damit nicht mehr.
- **Außerhalb des Ablaufs:** Eine eigene Datei mit `"version": "1"` als Text lädt wieder (`JsonFiles.VersionOf`).

## Messungen
Gegen Oracle 23 in einem eigenen Container, soweit nicht anders gesagt.
- **Tokenizer gegen Oracle:** jedes Zeichen der BMP in rund 30 Stellungen. Sechs Arten von Text las Oracle anders; an zwei davon schrieb eine Funktion mit autonomer Transaktion wirklich eine Zeile, obwohl die Sperre „lesend“ sagte. Kein Unterschied: CR in einem `--`-Kommentar, `/*/`, Zeilenumbruch in einem gequoteten Namen.
- **8-Bit-Zeichensatz:** Eine Test-PDB auf WE8MSWIN1252 umgestellt, über ODP.NET gelesen: Einige Zeichen kommen als Anführungszeichen, Kommentarzeichen oder Buchstabe an. Deshalb nimmt die Regel für Agenten nur ASCII und Buchstaben mit Akzent.
- **SQL im Literal (OA2), 2026-12-25:** `DBMS_XMLGEN.GETXML` mit Text nimmt keine Funktion (ORA-32034). Über `DBMS_XMLGEN.NEWCONTEXT` lief sie und schrieb.
- **External Table:** Oracle nimmt `FROM EXTERNAL (…)` auch ohne `LOCATION` an und scheitert erst am fehlenden Directory.
- **MCP-SDK 2.4.1:** liest 64 MB ohne Zeilenende ganz in den Speicher.
- **Rendern:** vorher 50 Rendervorgänge bei 50 Aufrufen.
- **Skript-Kopf:** 8-fache Größe kostete das 87-Fache (Beschreibung) und das 68-Fache (behaltene Zeilen beim Speichern).

## Nicht nachgestellt
- **Oracle 19c:** nichts zur Lesesperre dort gemessen.
- **OL3:** Die Grenze der Browser von rund 2.048 Zeichen stammt aus der Erinnerung, nicht aus einer Messung.
- **OL3, OL6:** Die Tests liefen erst nach dem Fix. Dass das Grid-Menü die Zahl der fehlenden Zeilen übergibt, prüft keiner.
- **OL10:** Getestet ist nur die Regel (`ProtocolCommand.RegistersAfterUpdate`), nicht der Zugriff auf die Registry.
- **OI8, OI14:** Die Grenzen sind getestet; wie lange ein überlanger Wert die Oberfläche vorher aufhielt, ist nicht gemessen.
- **External Table:** ob `PREPROCESSOR` wirklich ein Programm startet.
- **OA10:** Der Test nutzt Streams im Speicher, nicht die echte Pipe.

## Bekannte Grenzen
- **OL1:** Wird die App beendet oder neu verbunden, während der Tab wartet, kommt er mit ausgeschaltetem Beziehungsfilter zurück, sichtbar in der Filterleiste. Lädt das Modell lange, gibt es bis dahin keine Zeilen; Ausweg ist „Nicht warten“, danach nennt die Meldung den Filter als ausgeschaltet.
- **OL4:** Ein Dialog, der während eines offenen Link-Dialogs von selbst kommt (Schreibproblem, Vorschlag eines Agenten), liegt jetzt darunter (Backlog). Nach der Antwort auf den Link ist der Fokus nicht von selbst in der anderen Frage.
- **OL5:** Eine Tabelle mit unsichtbaren Zeichen im Spaltennamen lässt sich nicht verlinken, das Kopieren nennt den Grund.
- **OL9:** Ist der neue Schlüssel schon geschrieben, aber nicht committet, und die Zeile neu geladen, nennt der Link weiter den neuen.
- **OL10:** Wer die Registrierung vor dieser Version entfernt hat, wird beim nächsten Update noch einmal registriert.
- **OI3:** Verglichen wird der Name in der Sprache der Oberfläche: „Production“ ohne Haken bleibt in einer deutschen Oberfläche „Production“.
- **OI14:** Wer eine Datei mit mehr als 100 Anzeigespalten je Tabelle in der App ändert, schreibt die übrigen nicht zurück.
- **Tokenizer:** Ein `’` außerhalb von Literalen, etwa aus Word eingefügt, öffnet wie bei Oracle ein Literal und zieht die folgenden Statements bis zum nächsten `'` hinein.
- **SQL von Agenten:** Auch harmlose Texte mit den gesperrten Wörtern im Literal werden abgelehnt; für die Suche im Quelltext gibt es `search_plsql`.

Ideen und Reste stehen im Backlog („R23“).

## E2E

<!-- E2E -->

Vorgesehen; was oben nicht als geprüft steht, ist offen.

**Agenten**
1. `propose_changes` mit zusammengesetztem Schlüssel (ein Wert mit zwei Leerzeichen), einem Löschen und zwei Ändern: Der Dialog zeigt die Zählzeile und den Schlüssel untereinander.
2. `put_sql_in_editor` mit zwei Statements, das zweite weit rechts: Der Hinweis nennt „Statements: 2, davon keine reine Abfrage: 1“.
3. Relais über die echte Pipe: normale Sitzung, danach eine Zeile über 8 MB. Die Sitzung endet, eine neue geht.
4. Langsames `run_select`, währenddessen Freigabe auf „Kein Zugriff“: Der Agent bekommt keine Zeilen, die Meldung sagt „while the call ran“.

**Links**

5. Verbindung mit C#-Projekt, Modell-Cache gelöscht, Verbindung zu; Start mit einem Link über eine Beziehung nur aus dem Modell: Wartehinweis, dann Grid mit Filter, keine Abfrage ohne Filter im Log. Noch einmal mit „Nicht warten“.
6. Offene Arbeit, Fenster schließen, dann ein zweiter Start mit Link (`--data-dir`): Der Link-Dialog liegt oben, Fokus auf „Abbrechen“; Esc lässt die andere Frage stehen.
7. 100 Zeilen mit GUID-Schlüssel markieren, Link kopieren: Hinweis lesbar; dazu mit nicht mehr geladenen Zeilen.
8. `pages/open/index.html` mit kurzem und langem Link ansehen, Konsole ohne CSP-Fehler.
9. Nur in einer VM oder auf einem Testrechner (schreibt in die Registry): Registrierung entfernen, Update, danach wieder registrieren.

**Import**

10. `--import-appdata=<scratch>` mit zwei DBeaver-Projekten, eines mit leerer Datei: Verbindungen des anderen, das ausgelassene wird genannt.
11. Zwei Fenster: Vorschau mit „Überschreiben“ in A, dieselbe Verbindung in B auf schreibgeschützt, dann „Importieren“ in A: Hinweis im Fuß, Schloss in der Zeile, der zweite Klick speichert. Passt der lange Hinweis in den Fuß?
12. Vorschau mit Schema, App-Umgebung und ausgeblendeten Spalten: Die Zeile unter der Adresse ist lesbar.
13. Passwortabfrage mit einem User in Anführungszeichen, der ein `@` enthält.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
**Agenten**
- **Grenzen:** 8 MB je Nachricht, 16 wartende Aufrufe, 1.000 Zeichen je Skript-Beschreibung. Alternative: andere Werte.
- **Inline External Tables** sind für Agenten gesperrt. Der Preis: Eine Abfrage mit den Wörtern `EXTERNAL` und etwa `LOCATION` läuft nicht. Alternative: nur die Hilfe und ein DB-User mit reinen SELECT-Rechten.
- **OA3:** Wird die Freigabe strenger, verfällt die Antwort des laufenden Aufrufs. Alternative: ihn noch beantworten.
- **OA7:** Vorschläge mit Füllzeichen oder Variantenwählern werden abgelehnt, auch Emoji wie ❤️. Alternative: zulassen und sichtbar machen.
- **OA8:** „1.500“ in einer ganzzahligen Spalte wird abgelehnt. Alternative: als Dezimalzahl lesen.

**Links**
- **OL1:** Der Tab wartet auf das Modell und zeigt so lange keine Zeilen. Alternative: sofort ohne Filter zeigen und ihn später einschalten; das kostet eine Abfrage mehr, und kurz stehen falsche Zeilen da.
- **OL3:** Ein langer Link wird kopiert, mit Hinweis. Alternative: kein Hinweis, bis die Grenze gemessen ist.
- **OL4:** Der Link-Dialog liegt immer oben. Alternative: Der Link wartet, bis die andere Frage beantwortet ist.
- **OL5:** Namen mit unsichtbaren Zeichen ablehnen, Werte damit zeigen. Alternative: auch Werte ablehnen; Daten können solche Zeichen aber enthalten.
- **OL10:** „Entfernen“ gilt auch für Updates. Alternative: ein Update registriert wie bisher.
- **OL11:** FK-Spalten nur im Link-Dialog. Alternative: auch in Tab-Kopf und Vorlagen-Tooltip, dort wird es länger.

**Import und Dateien**
- **OI1:** Hat sich eine Verbindung geändert, wird nichts gespeichert und die Vorschau erneuert. Alternative: still mit dem aktuellen Stand speichern.
- **OI3:** Gleicher Name und gleicher Haken wie eine eingebaute Umgebung heißt die eingebaute, ohne Haken „Produktion (2)“. Alternative: ablehnen.
- **OI4:** Hat die eigene Verbindung kein Standardschema, kommt das der Datei, sichtbar in der Vorschau. Alternative: „keins“ behalten.
- **OI5:** `name/passwort` und `name@db` ohne Anführungszeichen werden abgelehnt, angezeigt wird nur der Teil davor. Pfade mit unsichtbaren Zeichen zählen erst mit dem Haken. Alternative: den User beim Import kürzen.
- **Unsichtbare Zeichen (Code-Review, 3):** Der Variantenwähler eines Emojis (❤️) bleibt in Namen von Verbindungen und Gruppen, in Umgebungen fällt er weg (❤), in Usern, Adressen und Tabellennamen aus Links führt er zur Ablehnung. Alternative: in Umgebungen behalten und nur beim Vergleich ignorieren.
- **JDBC-URL (Code-Review, 8):** Ein Alias hinter zwei `@` und ein Descriptor mit unbekannten Einträgen erscheinen als „…“. Alternative: mehr zeigen, mit dem Risiko eines Passwortteils.
- **OI6:** Eine Datei, die kein UTF-8 ist, wird als Windows-1252 gelesen. Alternative: ablehnen und den Grund nennen.
- **Grenzen:** 500 `@param` und 500 `@target` je Skript, 20 gemeldete Fehler je Skript-Kopf, 300 Zeichen je Wert einer Verbindung, 20.000 für ausgeblendete Spalten, 100 Anzeigespalten je Tabelle. Alternative: andere Werte.

## Zu entscheiden (nicht gebaut)
- **Trenner außerhalb von ASCII im eigenen SQL-Editor:** `q'§…§'` lehnt seit `fix/backlog-core` auch der SQL-Editor ab, vorher lief es. Nötig ist das nur bei Datenbanken mit 8-Bit-Zeichensatz. Vorschlag: im Editor wieder erlauben, für Agenten gesperrt lassen. Alternative: so lassen, die Meldung nennt `q'[…]'`. Nicht gebaut, weil es die Lesesperre lockert.
- **Geteilte Skripte wie SQL von Agenten prüfen:** Ein Skript aus einem geteilten Ordner ist fremder Text, läuft aus der Zelle aber nur durch die Sperre der Session, die Zeichen eines 8-Bit-Zeichensatzes nicht kennt. Vorschlag: dafür auch `AgentSql`. Alternative: so lassen, die Sperre ist eine Stolperfalle, keine Grenze.
- **Import einer FerretSharp-Datei liest typisiert:** Ein Feld mit falschem Typ lehnt weiter die ganze Datei ab. Vorschlag: nur den Eintrag als „nicht unterstützt“ zeigen, solange ein anderer lesbar ist. Alternative: so lassen; die Ablehnung ist getestet.

## Nachtrag: Code-Review

Eigener Reviewer-Agent, geprüft bis `00824cb9`: 2× S, 3× M, 6× K, alle behoben. Zu jedem hier behobenen Befund gibt es einen Test, der ohne den Fix scheitert.

- **1, S, behoben:** Ein langes `put_sql_in_editor` hielt das Fenster an. `InListColumn` merkt sich auch „keine IN-Liste“ (60 KB vorher 13 s, jetzt unter 0,1 s; 1 MB rund 1 s), und die Statements zählt die Toolbox auf dem Pool-Thread (`AgentSqlRequest.Statements`, `NotQueries`).
- **2, S, behoben in PR 3 (`fix/backlog-core`):** SQL im Literal (OA2).
- **3, M, behoben:** Ein Begriff von „unsichtbar“ (`VisibleText.IsHidden`) für Import, Links, Umgebungen und Validator, auch für Host, Service, Build-Konfiguration und „zwei Umgebungen heißen gleich“. Manche Füllzeichen sind für Unicode Buchstaben (U+3164). `emoji: true` lässt den Variantenwähler in Namen von Verbindungen und Gruppen, aber nur hinter einem Symbol.
- **4, M, behoben in PR 3 (`fix/backlog-core`):** `run_script` lehnte gewöhnliche deutsche Skripte ab. Der Satz in der Hilfe (`HelpText.Agents_RunSelect`) steht hier.
- **5, M, behoben:** Ein Skript-Kopf meldet höchstens 20 Fehler und die Zahl der übrigen (`ScriptHeaders.MaxErrors`), jeder auf 300 Zeichen gekürzt.
- **6, K, behoben in PR 3 (`fix/backlog-core`):** Die Wortregeln trafen Spaltennamen mit Unterstrich.
- **7, K, behoben in PR 3 (`fix/backlog-core`):** `FOR UPDATE` mit Akzent.
- **8, K, behoben:** `JdbcUrl.ForDisplay` zeigt nur, was sich als Adresse liest: Host, Port, Service oder SID, einen Alias, einen Descriptor aus bekannten Einträgen. Der Rest ist „…“.
- **9, K, behoben:** Gezählt wird, was wirklich entpackt wurde. Ein zu großer Export wird weiter abgelehnt.
- **10, K, behoben:** Der DbContext steht in der Vorschau hinter der Konfiguration und wird mit den Pfaden geprüft (Länge, unsichtbare Zeichen). Wie sie zählt er erst mit dem Haken, deshalb nicht in `ImportLimits.TooLong`.
- **11, K, behoben:** Der Vorschlagsdialog zeigt Schlüssel und Werte über `VisibleText.Reveal`; ein Zeilenumbruch erscheint damit als `↵` statt als neue Zeile.

**Bekannte Grenze zu 3:** Gespeicherte Verbindungen laden unverändert. Enthält ein User ein solches Zeichen, verlangt der Dialog beim nächsten Speichern einen anderen; mit einem solchen Host, Service oder TNS-Alias lehnt schon das Verbinden ab.

Letzter Durchgang, nur die Korrekturen: 1× M, 2× K.
- **M, behoben:** Ein Muster für ausgeblendete Spalten mit unsichtbarem Zeichen traf keine Spalte. Beim Speichern wird es jetzt abgelehnt; ein schon gespeichertes verbirgt die gemeinte Spalte, statt verworfen zu werden (sonst wären freie Abfragen von selbst wieder offen).
- K: „Umgebung der App merken“ scheitert an einer solchen alten Verbindung; behoben in `fix-connection-edits-two-windows.md`. Die Meldung beim Umbenennen einer Gruppe nennt die Verbindung schon.
- K, Backlog: Editor-Markierungen für tausende unbekannte Direktiven und eine sehr lange Beschreibung im Tooltip eines Skripts; ZWJ in Emoji-Namen.
