# ADR 0061: Designer-Änderung auf weitere Verbindungen

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt); Nachtrag WP-118 (2026-12-15)
- Datum: 2026-12-06
- Paket: WP-105 (`docs/work-packages/wp-105-designer-rollout.md`)

## Kontext

Der Nutzer pflegt dieselbe Tabelle auf vielen Systemen (DEV, TEST, Abnahme, Prod – bei einem Projekt in einer Verbindungsgruppe, bei einem anderen auf zwei Gruppen für zwei Standorte). Eine Spalte, die er im Tabellen-Designer auf DEV anlegt, musste er bisher auf jedem weiteren System einzeln nachziehen: Skript speichern, auf der nächsten Verbindung öffnen, ausführen – oder je Ziel über den Schema-Vergleich (WP-83, dort bewusst ein Ziel je Lauf). Ob Flyway noch genutzt wird, ist offen (Backlog).

## Entscheidung

### Entschieden (Nutzer, 2026-12-06)

- **Erweiternde Änderungen sollen sofort auf allen Systemen verfügbar sein**, Änderungen an Bestehendem kommen mit dem Release.
- **Einstufung:** erweiternd sind eine neue Tabelle, eine neue Spalte mit NULL oder Default, ein Kommentar, eine längere Spalte; ändernd sind Löschen, Umbenennen, ein anderer oder kürzerer Typ, NOT NULL, ein Default, eine neue NOT-NULL-Spalte ohne Default, ein neuer FK oder Check.
- **Gemerkte Auswahl je Gruppe:** Beim einen Projekt liegen alle DBs in einer Gruppe, beim anderen auf zwei – die Verbindungen des zweiten Standorts hakt man einmal an, danach sind sie vorgewählt.
- Start des Pakets mit `/ship-wp` und „Wenn offene Fragen sind, mache bitte direkt Vorschläge“; der Plan unten wurde mit „Ja, loslegen“ angenommen.
- Nach dem Code-Review (2026-12-06): `NUMBER(p)` → `NUMBER` ohne Präzision ist ändernd (bekommt Nachkommastellen). Die Leiste bleibt, bis die Änderung auf einer Verbindung lief (ein Statement) oder ihr ✕ geklickt wird. Gemerkt wird nur nach einer erweiternden Änderung; ein bewusst abgehaktes Ziel fällt heraus, nicht angefasste, gerade nicht lauffähige behalten ihren Platz.

### Vorschlag (nicht bestätigt) – so gebaut

- **Die Absicht wird übertragen, nicht der Skripttext.** `TableChange` hält die Tabelle vor dem Lauf, den Entwurf und ob die Audit-Tabelle mitlief. `TableRollout.Onto` legt den Entwurf auf die Tabelle des Ziels (Spalten und Constraints nach Namen, von Oracle benannte Constraints nach Inhalt, FK-Ziele im eigenen Schema auf das Schema des Ziels), nur die Attribute, die die Änderung anfasste; der Plan entsteht dann mit `TableDesign.Plan` gegen Tabelle und Daten des Ziels – dieselben Prüfungen und Zählungen wie im Designer. Was dort schon da ist, fällt weg; eine Spalte, die die Änderung ändert und die dort fehlt, ist ein Konflikt (nichts läuft).
- **Die Einstufung (`ChangeReach`) gilt je Ziel:** Eine Spalte, die auf DEV länger wird und auf dem Ziel schon länger ist, würde dort gekürzt – ändernd. Sie steuert nur Vorauswahl und Hinweis, sperrt nichts.
- **Vorauswahl:** erweiternd die gemerkte Auswahl der Gruppe der Quelle, ohne gemerkte Auswahl alle Verbindungen dieser Gruppe (Prod eingeschlossen); ändernd nichts. Gemerkt wird beim Lauf in `connection-groups.json` (`rollout`, Gruppe → Verbindungs-Ids, folgt Umbenennen und Zusammenlegen; Version bleibt 1), nach der Regel oben.
- **Die Bestätigung hält Ziele und Plan fest:** Es läuft nur, was sie zeigte, mit dem Plan, den sie zeigte; ein Ziel in Prüfung ist nicht lauffähig (Review).
- **Kein neuer Weg zur Datenbank:** Gelesen wird über die Explorer-Session des Ziels (Schema-Cache), gezählt über den Leseweg seines aktiven Workspaces, ausgeführt über `StatementRunner.RunDdlAsync` im aktiven Workspace – der Schemaweg (`ExecuteDdlAsync`) mit allen Schranken (ADR 0019). Ein gesperrter Workspace (Prod) läuft erst nach dem Freischalten über den üblichen Dialog; eine offene Schreibtransaktion wird nur zurückgerollt, wenn die Zeile das sagt.
- **Lauf nacheinander, nicht parallel** (VPN, Fehler zuordenbar, `ALTER TABLE` sperrt kurz). Ein Fehler stoppt nur sein Ziel, die übrigen laufen weiter; Abbrechen stoppt das laufende Statement und startet kein weiteres Ziel. Nach dem Lauf wird jedes Ziel neu geprüft.
- **Tablespaces und Audit des Ziels:** neue Tabellen und Indizes gehen dorthin, wo das Schema des Ziels sie hinlegt (`Tablespaces.ForTable`/`ForIndexes`); die Audit-Tabelle folgt der Vorlage der Zielverbindung (WP-51) und wird dort nur angelegt, wenn der Lauf auf der Quelle sie angelegt hat und die Einstellung es erlaubt.
- **Oberfläche:** Nach einem Designer-Lauf in einem Zug zeigt die Spaltenansicht eine Leiste „Weitere Verbindungen …“; der Dialog ist global (Zustand in `RolloutService`, Singleton), übersteht den Verbindungswechsel, verbindet Ziele im Hintergrund (`ConnectionHub.OpenInBackground`, `WorkspaceLifecycle.ConnectInBackgroundAsync`) und fragt eine Bestätigung für alle Ziele (Prod fett, Zurückrollen genannt).

## Folgen

- Ein neues Element des Designer-Entwurfs braucht eine Regel in `TableRollout` (Übertragen) und in `TableRollout.Reach` (Einstufung) – sonst geht es auf Zielen verloren oder zählt still als erweiternd.
- Nach einem Lauf, der auf halbem Weg scheiterte, enthält der Entwurf nur noch den Rest: Dann wurde nichts angeboten – seit WP-118 die ganze erste Änderung, solange der Rest unverändert ist (Nachtrag unten).
- Der Baustein (Zielliste mit Status, DDL und Ergebnis je Ziel) ist der Kandidat für den DDL-Vorschlag des Schema-Vergleichs auf mehreren Zielen (Backlog).

## Nachtrag WP-118: vor dem ersten Lauf auf weitere Verbindungen (2026-12-15)

### Entschieden (Nutzer, 2026-12-14, Vorschläge beim Start am 2026-12-15 bestätigt)

- **Einstieg im Designer:** „Ausführen auf …“ neben „Ausführen“ öffnet denselben Dialog vor dem ersten Lauf. Die Quelle steht als erste Zeile darin, fest angehakt; Prüfen, Verbinden, Freischalten, Bestätigen und Lauf wie oben. Die Leiste in der Spaltenansicht bleibt für „erst hinterher gemerkt“.
- **Vorauswahl und Merken wie oben**, ohne die Quelle.
- **Reihenfolge und Fehler:** Die Quelle läuft zuerst; scheitert sie oder wird sie abgebrochen, startet kein Ziel (sie ist die Referenz). Ein Konflikt auf einem Ziel blockiert die Quelle nicht. Die Bestätigung hält auch die Quelle mit ihrem Plan fest.
- **Nach dem Lauf** zurück zum Tab, aus dem der Dialog kam (auch über die Leiste). Was „Entsperren …“ im Dialog freigeschaltet hat, wird wieder gesperrt; was vorher schon freigeschaltet war, bleibt.
- **Der Designer schließt erst, wenn die Quelle durchgelaufen ist;** scheitert sie, bleibt er mit dem Rest-Entwurf offen.
- Bestätigte Vorschläge: Die Quelle läuft im Workspace des Designer-Tabs. „Ausführen auf …“ ist frei wie „Ausführen“ (auch: Workspace schreibbar). Wiedergesperrt wird nach jedem Lauf und beim Schließen des Dialogs ohne Lauf. Nach einem Lauf, der auf halbem Weg scheiterte, bekommen andere Verbindungen die ganze Änderung des ersten Laufs, solange der Rest nicht bearbeitet wurde (Backlog-Punkt aus WP-105). Als „auf eine andere Verbindung gebracht“ zählt nur ein Statement auf einem Ziel, nicht auf der Quelle.

### So gebaut

- **Kein zweiter Weg:** Der Designer übergibt dem `RolloutService` seinen Plan (`RolloutSource`: Workspace, Schritte, Warnungen, Hinweise) und dieselben Rückmeldungen wie `DdlDraftPanel` (`Ended` vor dem Neuladen des Schemas, danach `OnRan`/`OnFailed`). Die Quelle ist ein `RolloutTarget` mit `IsSource` und festem `Workspace`; sie wird nie geprüft (ihr Plan ist der des Designers) und läuft über denselben `StatementRunner.RunDdlAsync` (Schemaweg, ADR 0019).
- **Nach ihrem Lauf ist die Quelle erledigt** (`RolloutBlock.NothingToRun`): Nach einem Erfolg dürfen die übrigen Ziele noch laufen, wie nach einem Designer-Lauf; nach einem Fehler läuft nichts mehr, der Designer übernimmt (E2E).
- **Wiedersperren** über `RolloutService.RequestUnlock`, das sich den Workspace merkt; gesperrt wird über `WorkspaceLifecycle.LockAsync`, nur was danach noch freigeschaltet ist.
- **Die Quelle läuft nur mit dem Plan, den ihr Designer noch zeigt** (`RolloutSource.Valid`, sonst `RolloutBlock.Stale`): Über einem Tab in eigenem Fenster ist der Dialog nicht modal (Review WP-118).
- **Dieselbe Tabelle wie die Quelle** (gleiche Adresse, gleiches gezeigtes Schema, auch über die Leiste) ist nie ein Ziel: vor dem Lauf geplant oder gegen Details aus dem Cache von vorher geprüft, liefe die Änderung dort zweimal (Review WP-118, Entscheidung des Nutzers).
- **Erste Änderung nach einem Teil-Lauf:** `DesignerSession.First` (`FirstRun`) hält die Änderung des ersten Laufs und den Rest, wie er nach dem Lauf über die Tabelle gelegt wurde – einmal; `TableDraft.SameAs` vergleicht Stück für Stück. Ein bearbeiteter Rest ist weder die erste Änderung noch der Rest: Dann wird nichts angeboten (Vorschlag, nicht bestätigt).

## Nachtrag R18 (2026-12-24, Tiefen-Review 3.83.0 Tabellen-Designer)

Vom Nutzer vorab freigegeben („setze die beste Lösung direkt selbstständig um“), im Einzelnen nicht bestätigt:

- **Die Bestätigung hält auch Workspace und Transaktion fest** (`RolloutRun`). Das Ziel läuft im bestätigten Workspace, auch wenn dort inzwischen ein anderer gezeigt wird. Kamen Schreibvorgänge dazu, läuft es nicht und sagt es.
- **Ein Ziel, das durchlief, ist nicht mehr angehakt.** „Schon erledigt“ erkennt der Plan an der Definition; vertauschte Namen gleichen Typs lassen sich so nicht unterscheiden.
- **Wie weit ein Ziel ist, sagt der durchgespielte Lauf** (`TableRollout.Stand`, Code-Review): Für Spalten, die über ihre Namen zusammenhängen (löschen, umbenennen, neu), wird jeder Haltepunkt gebildet; das Ziel steht an dem einen, dessen Namen es hat und dessen Definitionen nicht widersprechen. Keiner oder mehrere: Konflikt, nie raten. Eine Abweichung am Ziel (Default, Länge, NULL) stört nicht, solange die Typfamilie die Spalte erkennen lässt. Bei lauter gleichen Definitionen („`X_ALT` löschen, `X` → `X_ALT`, `X` neu“) ist deshalb auch ein unberührtes Ziel ein Konflikt; Ausnahme bleibt der Tausch (gilt als zu tun). Nicht zu unterscheiden ist auch „`B` löschen, `A` → `B`“ gleicher Typen auf einem Ziel, das `A` nie hatte: Es sieht aus wie fertig und gilt so; gelöscht wird dort nichts.
- **Ein halb fertiges Ziel bekommt den Rest**, an jedem Haltepunkt: Spalten, Schlüssel, ersetzte Checks, NOT NULL, FK-Indizes und Kommentare, der Audit-Teil nur, wenn ihm etwas von dieser Änderung fehlt. Nicht erkennbar ist ein Fremdschlüssel, der für eine neue Löschregel gelöscht, aber nicht wieder angelegt wurde: Konflikt „fehlt dort“.
- **Dieselbe Tabelle** ist gleiche Adresse und gleiche Zieltabelle (nicht nur gleiches Schema), auch unter den Zielen: Sie läuft dort einmal.
- **Mehrere Änderungen** einer Tabelle stehen als je eine Leiste da, bis sie auf einer Verbindung liefen oder ihr ✕ geklickt wird.
