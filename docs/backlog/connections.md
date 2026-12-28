# Backlog: Verbindungen, Sessions, Workspaces

## Reste aus Reviews und Prüfungen

Gefundene Fehler, Lücken und Verdachtsfälle.

- **Zweites Fenster, offen aus dem E2E von WP-112:** Ziehen zwischen Monitoren mit verschiedener Skalierung (am Rechner des E2E alle 100 %), ein Link von außen (zweiter Start) in ein Nebenfenster, die Fork-Prüfliste für zwei WebViews (Maximieren, Ziehen aus dem Fenster, Ende des Browser-Prozesses).

## Kandidaten

Für ein Paket oder ein kleines Thema geeignet. Auswahl von Claude (nicht bestätigt), die Reihenfolge sagt nichts aus.

- Reaktionszeit über das VPN (seit 2026-10-11). Gebaut sind die Messung, das Schema aus dem Cache beim Verbinden, weniger Roundtrips je Tabelle und das Vorwärmen der Workspace-Session (WP-47, WP-86; `docs/work-packages/wp-86-vpn-roundtrips.md`, ADR 0059 und 0069). Zahlen über das VPN (2026-12-16, im Protokoll): Ein Roundtrip kostet etwa 50 ms, keine Aktion braucht mehr als 4. Die Wartezeit steckt jetzt in Abfragen auf dem Server und im Warten auf die Explorer-Session (Punkte *5.*–*7.*). Offen:
  - *2. Struktur einer Tabelle vorladen*, wenn man sie im Explorer überfährt: erst mit Zahlen aus dem Log entscheiden (WP-86).
  - *4. Grid:* Keyset-Paging (eigener Eintrag in `grid.md`; großes `OFFSET` wird linear langsamer, spürbar beim Sprung ans Ende großer Tabellen); den nächsten Block aus .NET vorladen, wenn der Nutzer in die Nähe des Blockendes scrollt, statt auf die Anforderung des AG Grid zu warten.
  - *5. Hintergrundarbeit nicht auf der Explorer-Session* (Zahlen aus WP-86, 2026-12-16): Nach dem Verbinden aus dem Cache laufen die Schema-Prüfung (12–21 s) und die Spalten des C#-Modells über die Explorer-Session. Die Struktur eines geöffneten Tabs wartete bis zu 3,5 s dahinter (eine Tabelle mit 188 Spalten: `Structure of …: 4048 ms, … 3480 ms waiting for the session`). Möglichkeit (Bericht eines Kollegen über Hänger beim Verbinden, 2026-10-14): beides auf einer eigenen Lese-Session, dann hat der Explorer die Session für den Nutzer frei; kostet ein Login mehr (~0,8 s, im Hintergrund).
  - *6. Langsame Dictionary-Abfragen* (Zahlen aus WP-86, 2026-12-16, Testdatenbank des Nutzers): Synonyme 2,6 s für 1 Roundtrip und 5 Zeilen (`SynonymsSql` liest alle `PUBLIC`-Synonyme und verbindet sie mit `ALL_OBJECTS`/`ALL_USERS`, gefiltert wird erst danach), Schlüssel und Fremdschlüssel von 5 Schemas 3,2 s, Spalten mit Schlüsselnamen 4,0 s (`ALL_TAB_COLS` mit Unterabfrage auf `ALL_CONSTRAINTS`). Im Testcontainer 0,1–2,2 s. Andere Formulierungen nur auf der Testdatenbank des Nutzers messbar (z. B. Varianten im SQL-Editor mit Zeit vergleichen). Spürbar vor allem beim Verbinden ohne Cache, dann wartet der Nutzer direkt darauf.
  - *7. Grid auf Tabellen ohne gültigen Primärschlüssel* (WP-86, 2026-12-16): Ein Block einer breiten Tabelle des Nutzers (188 Spalten) brauchte 7,6–13,2 s bei 2 Roundtrips – Zeit auf dem Server. Vermutung (nicht geprüft): kein `ENABLED VALIDATED` Primärschlüssel, dann sortiert die Abfrage nach `ROWID`, und Oracle liest und sortiert für die ersten 500 Zeilen die ganze Tabelle. Erst prüfen (Struktur des Tabs, Plan der Abfrage), dann entscheiden, ob der erste Block ohne Sortierung lesen darf oder ein eindeutiger Index statt des PK genügt.
- Warten und Fortschritt (Fortsetzung von WP-52, ADR 0027): auch für Grid-Flush (wartet mit `FOR UPDATE WAIT n`, dann der Sperrkonflikt-Dialog), COUNT und FK-Counts im Grid sowie für Workspaces im Hintergrund (Statusleiste); `GV$SESSION` für RAC, falls die Explorer-Session auf einer anderen Instanz landet als die Workspace-Session; eigene Session statt der Explorer-Session, falls die Anzeige hinter Schema-Aufrufen zu spät kommt.
- Lange offene Schreib-Transaktionen: Die Statusleiste warnt ab 10 min, und der Keep-alive hält die Session offen. Optional Erinnerung als Benachrichtigung oder automatischer Rollback nach einstellbarer Zeit.
- Fremde Sperren auf einer Tabelle (Ideensammlung 2026-10-28): Ein Hinweis am Tab, bevor man editiert, etwa „2 fremde offene Transaktionen halten Zeilen dieser Tabelle (OSUSER, MACHINE, seit 47 min)“. Dazu je Verbindung eine Liste „Sessions mit offener Transaktion älter als 30 min“, damit klar ist, wen man im Team anschreiben muss. Nur lesend über `V$LOCKED_OBJECT`, `V$TRANSACTION` und `V$SESSION`, dieselben Rechte wie WP-52, kein Kill; eigene Workspaces erkennt `ConnectionHub.FindSession` schon. Abgrenzung: WP-52 meldet erst, wenn das eigene Statement schon wartet.
- Passwortablauf ankündigen (aus der Suche nach weiteren Oracle-Funktionen ohne Pack-Lizenz, Auswahl des Nutzers 2026-12-28): beim Verbinden `USER_USERS.EXPIRY_DATE` und `ACCOUNT_STATUS` lesen (kein Recht nötig) und einige Tage vorher melden: „Passwort von APP auf Test läuft in 5 Tagen ab“. Offen: Schwelle, wie oft gemeldet wird, ob auch in der Verbindungsliste, und ob FerretSharp das Passwort ändern können soll (`ALTER USER … IDENTIFIED BY`; das Passwort darf nie in Log oder Verlauf). Prüfen, ob ODP.NET die Warnung ORA-28002 der Gnadenfrist meldet.
- Taskleiste und Windows-Benachrichtigung (Ideensammlung 2026-10-28): Fortschritt von Exporten, langen Abfragen und Solution-Builds im Taskleisten-Symbol (WPF `TaskbarItemInfo`, keine Bibliothek); eine Benachrichtigung „Export fertig“ bzw. „Abfrage nach 4:12 min fertig“, wenn die App nicht im Vordergrund ist – auch für die Erinnerung an lange offene Transaktionen (Eintrag oben). Windows-only, also Implementierung im App-Projekt hinter einem Host-Interface. Für die Benachrichtigung vorher wählen (ADR): `CommunityToolkit.WinUI.Notifications` (MIT; das Verbot in der `CLAUDE.md` betrifft nur `CommunityToolkit.Mvvm`) oder `AppNotificationManager` aus dem Windows App SDK; prüfen, ob die Velopack-Verknüpfung eine AUMID setzt. Dieselbe Technik braucht die „Benachrichtigung beim Beobachten“ ([Grid](grid.md)).
- Geteilte Ansicht im selben Fenster (Nutzer, 2026-12-07: „eventuell, ja“, nach WP-112): zwei Verbindungen links und rechts in einem Fenster, je Bereich eigene Verbindung, eigener Workspace und eigene Tab-Leiste, der Explorer folgt dem Bereich mit dem Fokus, Umgebung je Bereich gekennzeichnet. Baut auf dem Zustand je Fenster aus WP-112 auf (`docs/work-packages/wp-112-second-window.md`), danach vergleichsweise klein.

## Nur bei Bedarf

Vom Nutzer zurückgestellt oder nur sinnvoll, wenn im Alltag etwas stört. Zuordnung der Einträge von Claude (nicht bestätigt).

- Ausstehende Änderungen über das Neuverbinden retten (Review 3.83.0, A2; Entscheidung des Nutzers 2026-12-22: erst einmal nur fragen): Ausstehende Grid-Änderungen und Entwürfe einer verlorenen Verbindung überstehen „Neu verbinden“, statt nach Rückfrage verworfen zu werden. Zu klären: der Concurrency-Check gegen den neuen Stand, geschriebene Zeilen der verlorenen Transaktion, ein Commit mit offenem Ausgang.
- Workspaces über Verbindungen hinweg (derselbe Workspace auf Test und Prod; heute gehört ein Workspace genau einer Verbindung) – Variante d) beim Pinnen, aus WP-39 herausgenommen.
- Tastenkürzel je Verbindung systemweit (aus der Planung von WP-66 herausgenommen, Entscheidung des Nutzers 2026-10-28): Die Taste holt FerretSharp aus einem anderen Programm nach vorne, etwa aus Visual Studio, und verbindet. Dafür bräuchte es `RegisterHotKey` im App-Projekt hinter einem Host-Interface (UI/Core kennen kein Win32), und die Taste fehlt dann allen anderen Programmen. Erst angehen, wenn die Tasten aus WP-66 im Alltag nicht reichen. Sie liegen dann schon in `AppSettings.ConnectionShortcuts`, systemweit wäre ein Schalter je Taste.
- Team-Workspace im Repo (`.ferretsharp/`), Verbindungen ohne Passwörter. Einmaliger Import/Export von Verbindungen (auch aus DBeaver/SQL Developer) gibt es seit WP-35; die geteilte, immer aktuelle Datei bleibt hier.
- Verbindungsvorlagen (WP-116) exportieren und importieren (Entscheidung des Nutzers 2026-12-09: später); heute gehen nur die daraus angelegten Verbindungen als normale mit.
- Änderungen einer Vorlage nur an ausgewählte Verbindungen geben (Häkchen je Verbindung in der Abfrage von WP-117; Entscheidung des Nutzers 2026-12-10: zuerst alle oder keine).
- Workspaces speichern (Gesamt-Review 3.40.0, ST-10, gemessen in R6a): Jedes `ShellState.Dirty` (Zellbearbeitung, Filterklick, Monaco nach 250 ms) baut `TabState` für alle Workspaces aller Verbindungen und serialisiert alte und neue Liste zum Vergleich. 36 Workspaces mit 360 SQL-Tabs à 10 KB kosten 17 ms je Änderung, im Alltag weit weniger. Erst wenn es spürbar wird: `MarkDirty(workspaceId)` und nur diesen Workspace speichern.

## Kleines und Randfälle

Fortsetzungen gebauter Pakete, am ehesten nebenbei.

- Gespeicherter Stand (R28, Reste):
  - Knopf „Erneut lesen“ für Workspace-Dateien, die beim Verbinden nicht lesbar waren; heute erst mit dem nächsten Verbinden (GS5).
  - Kopien `.bad-…` und unlesbare Dateien einer gelöschten Verbindung mitlöschen, falls der Nutzer es will; heute nennt sie eine Meldung (GS7).
  - Den Bind-Werten im Verlauf schon beim Setzen des Hakens „Produktion“ nachgehen, nicht erst mit dem nächsten Statement (GS8).
  - Eine Größengrenze für die übrigen eigenen JSON-Dateien; heute liest FerretSharp auch eine riesige ganz.
- Import von Verbindungen (zusammengelegt am 2026-12-25):
  - JDBC-URLs mit Connect-Descriptor (`jdbc:oracle:thin:@(DESCRIPTION=…)`) und TNS-Alias lesen – `OracleAddress.Parse` kann beides, `JdbcUrl` nimmt bisher nur `host:port/service` und `host:port:SID` (in R5b bewusst nicht, wäre eine neue Fähigkeit).
  - TNS-Verbindungen aus DBeaver und SQL Developer importieren (WP-35 zeigt sie als „nicht unterstützt“): FerretSharp kennt TNS-Aliase (`TnsAliasAddress`), es fehlten nur Beispieldateien, um die Felder (Alias, `TNS_ADMIN`-Pfad) sicher zu lesen.
  - DBeaver-Verbindungstypen (eigene Namen und Farben) beim Import als Umgebungen übernehmen (aus WP-103, dort bewusst nicht gebaut).
- Verbindungsoptionen: TCPS/Wallet, Proxy-User, Kerberos/OS-Auth.
- Dauerbetrieb (R35, Rest des Reviews; Rechnungen und Orte in `docs/reviews/review-3.84.0-long-run.md`):
  - **Erst messen:** Explorer-Listen aller Verbindungen in der Seite (LM7, vorher R29 A23, größter gerechneter Posten; nur die gezeigte zeichnen, virtualisieren bräuchte andere Wege für Buchstabenleiste und „Im Explorer zeigen“), C#-Modell und Verwendungsindex je Verbindung (LM4; app-weit über Fingerprint und MVID teilen), weit gescrollte Tabs (LM5), LINQ-Hilfsprozess nach vielen Läufen (LM6; Neustart über `LinqConsoleRestart`). Echte Zahlen liefert eine Zeile je Stunde im Log (PR 319).
  - **Neuverbinden (LB3):** War die Verbindung unter einer Stunde weg, gilt der letzte Snapshot (gebaut); offen: app-weit höchstens 2 bis 3 Prüfungen zugleich, die gezeigte zuerst. Die Schema-Prüfung selbst nicht weglassen.
  - **DDL (LB4):** Struktur verborgener Tabs erst beim Zeigen vergleichen; Tabs mit ausstehenden Änderungen weiter sofort (Warnung).
  - **„Seit deinem letzten Besuch“ (LM8, vorher R29 A26):** ohne Änderungen `Baseline = seen with { Snapshot = now }`, das halbiert den Normalfall; ganz: den alten Stand nur zum Zurückschreiben aus der Datei lesen.
  - **Meldung mit Links (LM11):** in `WorkspaceLifecycle.Schema` nur die Id der Verbindung einfangen und beim Klick über den Hub suchen.
  - **Klein:** Ansichtswerte seltener speichern (LB9), Takte minimiert (LB10), Serverlast beim Trennen verwerfen (LM10), alte Stände des Schema-Vergleichs (LM12), Länge der Sprungkette (LM13), `RowWatch`/`EndedWatches`/`GridWriteHistory` (LM14), erste Seiten großer Skripte (LM15, Frage an den Nutzer).
