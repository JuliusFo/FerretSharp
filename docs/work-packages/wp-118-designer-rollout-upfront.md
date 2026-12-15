# WP-118 Designer: vor dem ersten Lauf auf weitere Verbindungen → Release 3.81.0

Frage des Nutzers nach WP-105 (2026-12-14): Die Ziele schon vor dem ersten Lauf wählen und alles zusammen ausführen, statt erst nach dem Lauf über die Leiste „Weitere Verbindungen …“. „Zusammen“ heißt nicht atomar: DDL committet in Oracle implizit. Nachtrag zu ADR 0061. Branch `wp/118-designer-rollout-upfront`.

## Entscheidungen des Nutzers
- 2026-12-14, beim Ausarbeiten (aus `docs/roadmap.md`):
  - **Eigenes Paket.** Einstieg im Designer: „Ausführen auf …“ neben „Ausführen“ öffnet den bestehenden `RolloutDialog` vor dem ersten Lauf; die Quelle ist die erste Zeile, fest angehakt, nicht abwählbar. Die Leiste in der Spaltenansicht bleibt für „erst hinterher gemerkt“.
  - **Vorauswahl wie heute** (gemerkte Auswahl der Gruppe bzw. alle der Gruppe; ändernd nur die Quelle), gemerkt erst nach dem Lauf und nur bei einer erweiternden Änderung.
  - **Reihenfolge und Fehler:** Die Quelle läuft zuerst; scheitert sie oder wird sie während ihres Laufs abgebrochen, startet kein Ziel. Ein Ziel, das scheitert, stoppt nur sich. Ein Konflikt auf einem Ziel blockiert die Quelle nicht. Die Bestätigung hält Ziele und Plan fest, die Quelle eingeschlossen.
  - **Nach dem Lauf** zurück zum Tab der Quelle; was der Rollout freigeschaltet hat, wird wieder gesperrt, was vorher schon freigeschaltet war, bleibt – auch über die Leiste (beantwortet die offene Frage aus WP-105).
  - **Der Designer schließt erst, wenn die Quelle durchgelaufen ist;** scheitert sie, bleibt er mit dem Rest-Entwurf offen.
- 2026-12-15, zum Start (`/ship-wp wp-118`, „Ich bestätige die Vorschläge, leg los.“):
  - Die Quelle läuft im Workspace des Designer-Tabs (nicht im aktiven der Verbindung).
  - „Ausführen auf …“ ist frei unter denselben Bedingungen wie „Ausführen“ (lauffähiger Plan, schreibbarer Workspace); sichtbar ab zwei Verbindungen.
  - Wiedersperren nach jedem Lauf und beim Schließen des Dialogs ohne Lauf.
  - Backlog-Punkt mitgenommen: Nach einem Lauf, der auf halbem Weg scheiterte, bekommen andere Verbindungen die ganze Änderung des ersten Laufs, solange der Rest-Entwurf unverändert ist.
  - Als „auf eine andere Verbindung gebracht“ (`HasRun`, die Leiste geht) zählt nur ein Statement auf einem Ziel, nicht auf der Quelle allein.

## Gebaut
- **Core** `TableDraft.SameAs`: vergleicht einen Entwurf Stück für Stück (Record-Gleichheit vergleicht Listen nach Referenz).
- **UI State** `RolloutService`: `RolloutSource` (Workspace, Schritte, Warnungen, Hinweise des Designers und seine Rückmeldungen `Ended`/`After`), die Quelle als `RolloutTarget` mit `IsSource` und festem `Workspace` (`RolloutSession.Upfront`, `All`), nie geprüft. `Runnable` liefert nichts, solange die Quelle nicht laufen kann oder gescheitert ist; `RunAsync` bricht nach einer gescheiterten oder abgebrochenen Quelle ab und gibt dem Designer ihr Ergebnis. Nach ihrem Lauf ist die Quelle erledigt (`NothingToRun`). `RequestUnlock` merkt sich, was der Dialog freischaltet, `LockAgainAsync` sperrt es nach jedem Lauf und in `CloseAsync`; `ShowOrigin` zeigt danach den Tab, aus dem der Dialog kam, im Fenster der Quelle.
- **UI State** `FirstRun` in `DesignerSession`: die Änderung des ersten Laufs und der Rest, wie er danach über die Tabelle gelegt wurde – `OfferFor` bietet die erste Änderung nur, solange der Entwurf dieser Rest ist.
- **UI** `DdlDraftPanel` „Ausführen auf …“ (`OfferRunOn`, `OnRunOn`); `TableDesigner` öffnet den Dialog mit seinem Plan und nimmt Ende und Fehler wie nach dem eigenen Lauf; `RolloutDialog`: eigener Titel und Text, die Quelle als erste Zeile mit Chip „Quelle“ (Haken fest, ohne „Erneut prüfen“), in der Bestätigung mit ihren Hinweisen und dem Satz, dass sie zuerst läuft; nach einer gescheiterten Quelle der Hinweis, dass keine andere Verbindung startet.
- **Tests:** Core `TableRolloutTests` (`SameAs`); UI `RolloutServiceTests` (Quelle zuerst im eigenen Workspace, Fehler und Abbruch der Quelle, Konflikt auf einem Ziel, Quelle nicht lauffähig, Wiedersperren nur des selbst Freigeschalteten, Rückkehr zum Tab), `FirstRunTests`, bUnit `RolloutDialogTests` (Quellzeile, Hinweis nach gescheiterter Quelle). Gegenproben gemacht.

## Abweichungen und Vorschläge (nicht bestätigt)
- **Ein bearbeiteter Rest-Entwurf** ist weder die erste Änderung noch der Rest: „Ausführen auf …“ und die Leiste bieten dann nichts an (wie vorher nach einem Teil-Lauf).
- **Nach einem Erfolg der Quelle** bleibt der Dialog offen; nicht gelaufene Ziele lassen sich noch ausführen wie nach einem Designer-Lauf (die Quelle läuft nicht noch einmal).

## E2E (2026-12-15, Testinstanz mit eigenem Container, echte Klicks)
- DEV, TEST, PROD in einer Gruppe, je ein Schema mit KUNDEN. Neue Spalte auf DEV über „Ausführen auf …“: Quelle oben und fest, TEST und PROD über „Angehakte verbinden“, PROD mitten im Ablauf entsperrt (Namen eintippen), Lauf auf drei; zurück auf DEV › KUNDEN, Designer zu, PROD wieder READ-ONLY, Spalte in allen drei Schemas.
- Fremde offene Transaktion auf FERRET.KUNDEN (sqlplus): Die Quelle startet nicht, kein Ziel läuft, Designer bleibt offen; nach dem Ende der Sperre erneut, PROD abgewählt (der Haken der Quelle lässt sich nicht abwählen).
- Weg über die Leiste nach einem normalen Lauf: PROD verbunden, entsperrt, ausgeführt, zurück zum Tab, PROD wieder gesperrt. Log ohne Warnungen und Fehler.
- **Befunde, behoben:**
  - Nach dem Lauf bot der Dialog „Auf 1 Verbindung ausführen …“ – die schon gelaufene Quelle noch einmal → die Quelle ist nach ihrem Lauf erledigt (Test).
  - Nach einer gescheiterten Quelle stand „Noch kann nichts Angehaktes laufen.“, obwohl das Ziel bereit war → eigener Hinweis, dass keine andere Verbindung startet und es im Designer weitergeht (bUnit).
- Nicht im E2E: der Teil-Lauf mit Rest-Entwurf (zwei Statements, das zweite scheitert) – nur in Unit-Tests.
- `tools/linux/Test-Linux.ps1` grün. Mit dem Oracle-Container des E2E daneben scheiterten 1–4 Tests aus `DetailPaneViewTests` (bUnit: Dispatcher kam nicht dran, die Docker-VM hat 2 GB); ohne ihn grün, auch auf `main` in der CI.

## Nachtrag: Code-Review (2026-12-15)
Getrennter Reviewer (Agent), zwei Durchgänge. Entscheidung des Nutzers zum ersten: „Alle, wie vorgeschlagen“ (zu 2 der Vorschlag „gleiche Adresse und gleiches Schema wie die Quelle → eigene Zeile, nie angehakt“, zu 1 die Gültigkeitsprüfung); zum zweiten: „Alle drei, A auch Leiste“.

**Erster Durchgang**
1. M – Der Rollout-Dialog ist über einem Tab in eigenem Fenster nicht modal: Dort ließ sich der Designer weiter bearbeiten, schließen oder selbst ausführen, die Quelle lief danach mit dem alten Plan, und die alte Instanz schrieb ihren Entwurf zurück. Behoben: `RolloutSource.Valid` (Designer noch da, gleiche Instanz, zeigt dieselben Schritte), sonst `RolloutBlock.Stale` mit Hinweis in der Zeile (Test).
2. M – Ein zweites Profil auf dieselbe Datenbank und dasselbe Schema bekam den vor dem Lauf geplanten Plan und führte ihn ein zweites Mal aus (ein Namenstausch hätte zurückgetauscht). Behoben: `RolloutTarget.SourceTable` (gleiche `Address`, gleiches `EffectiveSchema`), Zeile „dieselbe Tabelle wie die Quelle“, nie angehakt, geprüft oder gelaufen (Test). Ein TNS-Alias gegen Host/Port wird nicht erkannt.
3. K – Wiedersperren und Rückkehr fielen bei einer Ausnahme im Lauf aus: jetzt im `finally`, Rückmeldungen an den Designer gefangen und geloggt (Test).
4. K – Ein neu geöffneter Dialog (aus einem Satelliten) verlor, was der alte freigeschaltet hatte: wird übernommen; bei laufendem Dialog ein Hinweis statt nichts (Test).
5. K – Rückkehr nahm einen Zeitreise- oder beobachteten Tab derselben Tabelle: erst der Ursprungs-Tab, sonst wie `OpenTableIn` (Test).
6. K – Die Auswahl wurde vor der Quelle gemerkt, auch wenn sie scheiterte: erst nach ihrem Erfolg (Test).
7. K – Der Audit-Haken zählte nach einem Teil-Lauf nicht als Bearbeitung des Rests: `FirstRun.Audit` (Test).
8. K – Die Bestätigung nannte keine anderen schreibenden Workspaces wie die des Designers: je Zeile ergänzt (bUnit).
9. K – ADR 0061, „Folgen“, widersprach dem Nachtrag: angepasst.

**Zweiter Durchgang** (1, 3–9 gedeckt)
- A. K – Dieselbe Tabelle auch über die Leiste: Die Prüfung dort kann Details aus dem Cache von vor dem Lauf lesen und die Änderung erneut planen (vorher schon da). Behoben, die Zeile sagt dann „dort schon gelaufen“ (Test).
- B. K – Ein weiterer Lauf aus dem offenen Dialog nach der Quelle merkte die Auswahl nicht: behoben (Test).
- C. K – Die Zeile der Quell-Tabelle ließ sich anhaken (Haken ohne Wirkung, ein zweiter Klick strich das Profil aus der gemerkten Auswahl): behoben (bUnit).
- Bekannt, ohne Änderung: Scheitert das erste Lesen der Audit-Objekte und gelingt erst nach einem Teil-Lauf, verschwindet das Angebot der ersten Änderung (nie ein falsches).
