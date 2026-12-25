# Fixes: Nachprüfung des Nachtlaufs

Branch `fix/night-review-followup`, 2026-12-25, setzt auf `fix/connection-edits-two-windows` auf. Auftrag des Nutzers am Morgen: „Ja, hol das Review und die App-Prüfungen jetzt nach.“ Die sieben PRs des Nachtlaufs (Auftrag: `fix-flaky-tests.md`) endeten je mit Korrekturen, die niemand unabhängig geprüft hatte, und mit einer Liste „nicht in der App geprüft“.

## Review der letzten Korrekturen
Drei Reviewer-Agenten, nur die ungeprüften Commits. Ergebnis: 1× S, 5× M, 10× K.

| # | Schwere | Befund | Lösung |
|---|---|---|---|
| B1 | S | Erzeugte Konfiguration schnitt Nachkommastellen ab: Ein `decimal` auf `HasColumnType("NUMBER(10)")` steht im Export als „gespeichert als `int`“, `HasConversion<int>()` ging an eine Spalte `NUMBER(12,2)` (12,34 → 12; `long` lief über) | `PropertyCode.StoredAs` schreibt von Zahl zu Zahl keine Konvertierung |
| A1 | M | Doppelklick im Verlassen-Dialog beantwortete die neu gestellte Frage ungelesen, auch auf Prod | wie beim Commit-Dialog: Der zweite Klick zählt nicht (`LeaveDialog.AnswerAsync`) |
| A2 | M | `AgentSql` kannte Pakete von APEX und Spatial nicht, die SQL als Text nehmen (`APEX_ITEM`, `SEM_MATCH` …); aus der Oracle-Doku, nicht gemessen: Das Testimage hat sie nicht | in der Liste |
| B2 | M | Eine Konfiguration, die eine Extension-Methode aus ihrer Assembly registriert, galt als fremd und bekam die neue Zeile nicht | `ConfigurationSites.NotRegistered` fragt auch danach |
| C1 | M | Hielt die App, während sie ihre Methoden auflistete, und wurde dann getrennt, beantwortete sie kein Anhängen mehr (8 von 8 Apps) | Kommandos an eine App nacheinander (`AppCommands`; 0 von 96 Runden) |
| C2 | M | Der Haken „Produktion“ der Umgebung zählte beim Vergleich zweier Fenster nicht zum Schutz | zählt mit; der offene Dialog sagt, wenn die gewählte Umgebung Produktion wird oder nicht mehr ist |
| A3 | K | Doppelklick auf „Neu verbinden“ nahm das Angebot der nächsten Verbindung weg | nur das eigene Angebot |
| A5 | K | Eine Abfrage, die nach dem Verlust noch auf die tote Session traf, endete mit Fehler statt neu zu laufen | läuft einmal neu (`ReadSession.DropLost`) |
| A6 | K | Ein Test zur Serverlast hielt den Doppelklick nicht fest | Anspruch entfernt |
| A7, A8 | K | Ablehnung „External Table“ nannte keinen Ausweg; `1.fDBMS_…` kam durch | Text; Prüfung auch hinter `Zahl.` |
| C3 (K1) | K | Regel und Kommentare zum Mitschnitt verlangten noch das alte Verhalten | nachgezogen |
| C4 (K2) | K | Lücke zwischen Warnung und Schreiben in „Umgebungen verwalten“ | die genannten Verbindungen werden beim Schreiben geprüft |
| C5 (K3) | K | Eine Spalte, deren Name selbst ein unsichtbares Zeichen hält, ließ sich nicht mehr ausblenden | auch der bereinigte Name wird verglichen |

Nicht gebaut: B2 für Kontexte, die per Reflexion registrieren. A4 („Neu verbinden“ hinter einem offenen Zelleditor) nahm der Reviewer zurück: Der Dialog nimmt den Fokus, die Zelle endet dabei.

## In der App gefunden
Ein **halb getippter Wert in einem Tab mit eigenem Fenster ging verloren**, sobald das Hauptfenster schrieb, committete oder zurückrollte, ohne Hinweis. Zwei Stellen beendeten den Zelleditor: das Sperren während des Schreibens (`setEditable`) und das Neuladen danach (`reload`).
- Während des Schreibens bleibt ein offener Editor stehen; .NET lehnt den Wert so lange ab, der Editor öffnet dann wieder mit dem Text.
- Das Neuladen wartet, bis keine Zelle mehr bearbeitet wird (`editEnded`, `FerretGrid.ReloadAsync`). Ein währenddessen beendeter Wert ist sofort eine ausstehende Änderung (`IEditableGrid.IsOutdated`, `RowChange.OnOutdatedRow`); das nächste Lesen legt ihn über die neue Zeile (`ChangeTracker.Adopt`) und lässt fallen, was nichts mehr ändert. Das gilt auch für Füllen und Löschen und bis die neuen Zeilen da sind.
- Dazu: Ein langer Pfad in der Meldung einer gesperrten Datei lief aus der Karte von „Ins Projekt“.

## E2E (2026-12-25)
Testinstanz mit eigener DB, Bedienung per CDP (echte Windows-Eingabe kam nicht durch, der Rechner war gesperrt).
- **Commit auf Prod mit zwei Fenstern:** eine Zeile mehr, derselbe Wert geändert, inzwischen geschrieben – jedes Mal fragt der Dialog neu, vorher steht nichts in der DB.
- **EF Core 9 und 10** mit dem echten Oracle-Provider (Kopien von `samples/` mit angehobenen Paketen): Modell, Namen, Bericht, LINQ-Konsole mit Abfrage, `COUNT` und Projektion über eine Navigation.
- **Tabelle mit 1,2 Millionen Zeilen:** Scrollen bis ans Ende, sichtbare Zeilen richtig, die drittletzte geändert und geschrieben.
- **Beschädigte DBeaver-Projekte:** abgeschnitten, leer, Liste statt Objekt, unlesbare Zugangsdaten, kaputte Einträge; die heilen kommen, die anderen werden genannt, kein Passwort aus der JDBC-URL.
- **Agent über das echte Relais:** Wird die Freigabe während einer Abfrage entzogen, bekommt er nichts.
- **Ins Projekt:** Branch-Wechsel nach der Vorschau und gesperrte Datei – nichts geschrieben, mit Grund.
- **Server weg und wieder da:** Banner, Rückfrage zu ausstehenden Änderungen, neu verbunden.
- **Designer:** neuer UNIQUE auf eine Spalte, die danach umbenannt wird; Skript und Datenbank stimmen.
- **Nur-Lese-User ohne Synonyme:** Der Bericht nennt die Entities ohne Tabelle.
- **Schema-Vergleich:** Ein umgebauter Index gibt Spalten frei, die ein neuer braucht; der Vorschlag löscht und baut in der richtigen Reihenfolge, ausgeführt ohne Fehler.
- Nicht geprüft: Netzfreigabe über ein getrenntes VPN, Visual Studio (Stelle öffnen, ungespeicherte Änderungen), Registrierung von `ferretsharp://`, echte Mauseingabe.

CDP-Klicks setzen keinen Fensterfokus: Mit einem Tab in eigenem Fenster öffnet „+ LINQ“ im Hauptfenster dann im Workspace des Satelliten (`docs/e2e-testing.md`).

## Nachtrag: Weitere Durchgänge
Dieselben Agenten lasen nur die Korrekturen, bis nichts Ernstes mehr kam.
- **C#-Erzeugung (B), drei Durchgänge:** Eine Extension-Methode, die nur der andere Kontext aufruft, zählt nicht mehr (`MayServe`, M). `BINARY_DOUBLE` und `BINARY_FLOAT` behalten die Konvertierung zu ihrem eigenen Typ, der Treiber liest sie nur so (K). Zwei seltene Reste stehen im Backlog.
- **Mitschnitt und Verbindungen (C), zwei Durchgänge:** Der neue Integrationstest flackerte (1 von 42) und hängt sich jetzt mit derselben Quelle wieder an; ein eigener Test hält `AppCommands` fest (M). Ein Hinweis zur Umgebung, der erst nach dem Klick auf „Speichern“ kommt, bricht das Speichern ab; neue Verbindungen und Duplikate werden ebenso geprüft (K).
- **Getippter Wert (A), fünf Durchgänge:** Die erste Fassung legte den Wert auf die Zeile von vor dem Commit (S/M), die zweite merkte ihn außerhalb des Trackers, wo er beim Verlassen nicht zählte (S/M). Beim dritten Fund an derselben Stelle wurde der Ansatz ersetzt: Jede Änderung auf einer veralteten Zeile ist sofort ausstehend, das nächste Lesen legt sie über die neue Zeile. Danach noch: Der Vergleichswert früherer Änderungen derselben Zeile bleibt, sonst überschriebe ein Schreiben den Wert eines Kollegen ohne Konflikt (S); veraltet ist eine Zeile, bis ihr eigener Block gelesen ist (M); der LOB-Editor nimmt die jetzt gehaltene Zeile (M); Rückgängig und ein zurückgerollter Schlüssel (K).
LAST_PASS
