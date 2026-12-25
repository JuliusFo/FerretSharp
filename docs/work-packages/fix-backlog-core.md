# Fixes: Bekannte Fehler in Core und Oracle

Branch `fix/backlog-core`, 2026-12-25. Dritter Teil des Nachtlaufs (Auftrag: `fix-flaky-tests.md`), Vorgehen wie in `fix-backlog-ui.md`. Dazu vorgezogen aus dem Tiefen-Review „Eingaben von außen“: die Lücke in der Lesesperre.

## Lesesperre (Befund OA1, S)
Ein Agent konnte mit `run_select` außerhalb von Prod schreiben. `q'X…X'` nimmt in Oracle fast jedes Zeichen als Trenner, der Tokenizer kannte weder Zeichen aus zwei UTF-16-Einheiten noch Leerraum wie U+00A0. Der Rest des Texts lag für ihn im Literal, darin `WITH FUNCTION … PRAGMA AUTONOMOUS_TRANSACTION`. In einem eigenen Container nachgestellt: Die Funktion schrieb, mit vier verschiedenen Trennern und auch in einer Unterabfrage.
- Der Tokenizer liest den Trenner wie Oracle, `ReadGuardTests` prüft das gegen Oracle selbst.
- Beim Prüfen des Fixes fanden sich vier weitere Stellen, an denen Oracle ein Literal oder einen Namen anders enden lässt: `JSON_OBJECT(a:q'[…]')`, `uq'[…]'`, Literale mit `’` und Namen mit `”` am Anfang, alle gemessen und behoben, dazu `1dFOR UPDATE`. Für SQL von Agenten gilt deshalb zusätzlich eine Regel, die an keinem Ende eines Literals hängt (`IsAgentQuery`): `WITH` und `FUNCTION` oder `PROCEDURE` stehen nicht beide im Text, egal wo und in welcher Reihenfolge, und er enthält nur ASCII und Buchstaben mit Akzent (anderer Text als Bind).
- Die Sperre lehnt Abfragen mit eigener Funktion und unsichere Literale ab, SQL-Editor und SQL-Bedingung sagen es vorher.
- Widerlegt: `DBMS_XMLGEN.GETXML` mit einer Funktion im Text (ORA-32034), ein einzelnes CR als Ende eines `--`-Kommentars.

## Behoben
- **Sessions:** Stirbt nur eine Neben-Session (beobachteter Tab, Datenvergleich, Agent), gilt nicht mehr die ganze Verbindung als verloren. Schließen über stille Strecke dauert höchstens 10 statt 20 s. Zusätzlich gefunden: Ein Lesen des Schemas konnte so hängen, dass weder „Abbrechen“ noch die Zeitgrenze griff.
- **SQL-Editor:** Text-Variablen folgen der richtigen Spalte hinter `FORALL`, in den Zweigen von `UNION` & Co., in `INSERT … SELECT` und bei `spalte = (:p)`.
- **Schema-Cache:** Eine beschädigte Datei verhindert das Verbinden nicht mehr; Beziehungen und ihre Nachschlagelisten werden zusammen getauscht.
- **Vergleich und Designer:** fehlender Index neben einem neu gebauten, Constraint nach dem Umbenennen einer Spalte, Audit-Vorlage mit anderen Namen, Bitmap-Index unter einem neuen Schlüssel, Name einer Zieltabelle außerhalb der Liste.
- **Sonst:** Zugangsdaten in einem Trigger, Anzeigespalten auf stiller Freigabe, Planzahl der Serverlast, TraceEvent-Helfer für fremde Architekturen, `Start-TestInstance.ps1`, wiederholbare Skripte der Beispiel-DB.

## Nicht nachgestellt
- `LONG` im SQL-Editor kommt ganz an (bis 120.000 Zeichen gemessen); ein Test hält das fest.
- `TIMESTAMP WITH TIME ZONE` ohne Offset: Die Session nutzt die Region des Rechners (`Europe/Berlin`), Zelle und Filter stimmen also auch in der anderen Jahreshälfte überein. Der Randfall bleibt im Backlog.

## E2E (2026-12-25)
Testinstanz mit eigener DB: Zelle geändert und geschrieben, daneben eine Tabelle beobachtet, deren Session als SYS abgeschossen. Kein Banner, die Fußzeile nennt den Fehler, der Commit danach ging durch.
- Nicht geprüft: Container anhalten (echter Verlust, nur Unit-Tests), Designer und Vergleich in der App.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Nach dem Verlust einer Neben-Session gilt die Verbindung als verloren, wenn die Explorer-Session **5 s** nicht antwortet. Alternative: die 30 s des Keep-alive.
- In einem Trigger werden nur die Literale des Aufrufs maskiert, der Zugangsdaten übergibt. Alternative: alle wie bei Blöcken; ein Audit-Trigger stünde dann unbrauchbar im Verlauf.
- SQL von Agenten: `WITH` und `FUNCTION` oder `PROCEDURE` stehen nicht beide im Text, egal wo und in welcher Reihenfolge, und er enthält nur ASCII und Buchstaben mit Akzent (anderer Text als Bind). Der Preis: Eine Abfrage mit `WITH` und einer Spalte `FUNCTION` läuft für Agenten nicht. Alternative: nur prüfen, wo der Tokenizer die Klausel sieht; dann entscheidet wieder jede Abweichung von Oracle.

## Nachtrag: Code-Review (2026-12-25)
Eigener Reviewer-Agent: 1× S, 1× M, 4× K.
- **S:** Die erste Fassung der Prüfung für Agenten verglich zwei Lesarten des Texts und ließ sich mit gemischten Zeichen umgehen. **Behoben**, siehe zweiter Durchgang.
- **M:** Ein Lesen, das hinter einem anderen auf eine verlorene Neben-Session wartete, endete still als „abgebrochen“, sein Block blieb leer. **Behoben:** Es läuft einmal auf der nächsten Session (`ReadSession.DropLost`).
- K, behoben: Schema im Hinweis zum Umbenennen eines Index, Namen neben Fremdschlüsseln nach dem Verlust einer Neben-Session, Abbruch beim Schließen der Index-Ansicht auf dem UI-Thread.
- K, gelassen: die 5 s der Explorer-Session (oben, nicht bestätigt).

Zweiter Durchgang, nur die Korrekturen: 1× S, 2× M, 2× K.
- **S und M:** Auch der Ausdruck, der `WITH FUNCTION` im ganzen Text suchte, ließ sich umgehen (ein Zeichen wie `×/`, das wie das Ende eines Kommentars aussieht), und 240 KB `with/*` hielten ihn 25 s auf. **Behoben:** durch die Regel oben ersetzt, ohne Ausdruck.
- **M, widerlegt:** `1=1FOR UPDATE` sperrt nicht. Oracle liest wie der Tokenizer `1F OR` und meldet ORA-00936 (gemessen, `ReadGuardTests`).
- K, behoben: Der Test zur angeklebten Sperre vergleicht die Fehlernummer; Tests für das Schema im Umbenennen-Hinweis und für den Verlust, den der Keep-alive bemerkt. Ohne eigenen Test: die Namen neben Fremdschlüsseln (`GridDisplayNames`).

## Zu entscheiden (nicht gebaut)
- Designer: beim Löschen eines Schlüssels `KEEP INDEX` oder `DROP INDEX` ausdrücklich schreiben?
- Designer: Welche Spalte bekommt eine zweite FK-Spalte vorgeschlagen, wenn das Ziel nur einen einspaltigen Schlüssel hat?
- Vergleich: einen geänderten Fremdschlüssel zuerst mit `ENABLE NOVALIDATE` anlegen, damit bei verletzenden Zeilen nicht gar keiner steht?
