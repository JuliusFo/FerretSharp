# ADR 0078: Schema-Verlauf – Vorabfrage vor dem Lesen, zuletzt gelesen neben gesehen

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-28
- Paket: WP-120 (`docs/work-packages/wp-120-schema-history.md`); erweitert ADR 0059

## Kontext

„Änderungen seit dem letzten Besuch“ (ADR 0059) vergaß, was es fand, sobald der Nutzer es angesehen hatte, und prüfte nur einmal je Verbinden. Gewünscht war ein Verlauf, der möglichst auch im Hintergrund nachzieht. Die Struktur eines Schemas zu lesen kostet über das Kunden-VPN viele Sekunden, und im Alltag sind zwölf und mehr Verbindungen offen.

## Entscheidungen des Nutzers (2026-12-22, 2026-12-28)

- Nur Schema-Änderungen, keine Daten. Wer es war, fehlt; der Zeitpunkt ist ein Zeitraum zwischen zwei Prüfungen; geänderter PL/SQL-Quelltext fällt nicht auf.
- Eine billige Vorabfrage entscheidet, ob die Struktur gelesen wird, im Hintergrund und **auch beim Verbinden**.
- DDL aus FerretSharp steht im Verlauf als eigenes und zählt nicht im Chip, mit dem, was Oracle dabei mitnimmt (Trigger einer gelöschten Tabelle, Fremdschlüssel auf sie oder auf einen gelöschten Schlüssel). Was dadurch ungültig wird, zählt weiter, ebenso ein INSTEAD-OF-Trigger, den `CREATE OR REPLACE VIEW` still löscht.
- Etwa alle 15 min je offener Verbindung auf der Explorer-Session, nach der Messung über sein VPN (387 ms).

## Umsetzung (Vorschlag, nicht bestätigt)

- **Zwei Stände:** Der gesehene (`SeenState`) beantwortet „was ist neu für mich“, der zuletzt gelesene (`LastReadState`) „was ist seit der letzten Prüfung passiert“. Gegen den gesehenen verglichen stünde eine Änderung bei jeder Prüfung erneut im Verlauf.
- **Erst der Verlauf, dann der gelesene Stand.** Bricht die App dazwischen ab oder nimmt die Verlaufsdatei den Eintrag nicht an, findet die nächste Prüfung die Änderung noch einmal – schlimmstenfalls steht sie doppelt da, nie fehlt sie.
- **Die Vorabfrage** (`ObjectStamps`) liest Name, Art, Status und `LAST_DDL_TIME` der Tabellen, Indizes, Views und PL/SQL-Einheiten aus `ALL_OBJECTS`, als ganze Liste: Gelöschtes fiele sonst nicht auf. Die Stempel werden **vor** Struktur und PL/SQL-Liste gelesen; eine Änderung dazwischen löst bei der nächsten Prüfung noch ein Lesen aus. `LAST_DDL_TIME` zählt nur Sekunden: Eine Zeit der laufenden Sekunde wird weggelassen und gilt beim nächsten Mal als bewegt. Keine Antwort oder eine leere heißt „nicht bekannt“, nie „nichts bewegt“.
- **Belegt durch einen Test, nicht durch die Doku:** `ObjectStampTests` führt jedes DDL aus, das der Schema-Vergleich sieht, und verlangt, dass sich ein Stempel bewegt. Das trägt die Entscheidung, beim Verbinden nicht zu lesen.
- **Nur PL/SQL bewegt:** Dann wird nur dessen Liste gelesen. Beim PL/SQL zählen neu, weg und der Status, nicht die Zeit – Grants und Kompilieren bewegen sie ständig. Auch „wieder gültig“ wird übernommen, sonst fiele das nächste Ungültigwerden nicht auf.
- **Eine Verbindung je Minute** (`SchemaWatch`), die am längsten wartende zuerst, höchstens alle 15 min je Verbindung, die Struktur höchstens alle 30 min je Verbindung, auch über Neuverbinden hinweg. Das Verbinden selbst hält sich nicht daran: War die Verbindung länger als eine Stunde weg oder wurde ihre Struktur seit dem Start noch nicht gelesen, liest es wie bisher sofort, wenn sich etwas bewegt hat. Damit gibt es weder nach dem Start noch nach dem Aufwachen einen Stau; direkt nach dem Aufwachen prüft zuerst der Keep-alive. Nie, wenn auf der Explorer-Session gerade etwas läuft, mit einer eigenen Grenze von 20 s.
- **Anmelden:** Die Vorabfrage öffnet keine Session; die Struktur liest der Weg des Schema-Vergleichs, der nach einer abgelehnten Anmeldung keinen weiteren Versuch macht (`connections.md`).
- **Der Verlauf ist kein Cache** und liegt im Datenordner; er hält Namen und Definitionen, auf Prod auch den Text von Check-Bedingungen und Defaults (wie bisher der gesehene Stand), nie Zeilenwerte.

## Folgen

- Verbinden kostet ohne Änderungen eine kurze Abfrage statt des Snapshots.
- Ein Schema, in dem ein Job ständig `TRUNCATE` oder Grants macht, wird alle 30 min gelesen, ohne dass etwas im Verlauf steht. Das Log nennt es („moved … 0 changes“).
- Nicht erkannt: ein Trigger eines fremden Schemas, den nur `ALL_TRIGGERS` zeigt (erst beim nächsten Verbinden), und ein Index, der in einem anderen Schema als seine Tabelle liegt (mit der nächsten anderen Bewegung). Vergleicht der Schema-Vergleich künftig mehr, muss der Test das DDL dazu bekommen.
- Eine App ohne diesen Stand (Update, neuer Rechner) liest einmal wie bisher.

## Nachtrag (R38, 2026-12-29)

Vom Nutzer bestätigt (2026-12-29): eigenes DDL nur bis zum Beenden der App merken, beim Wechsel der Sicht ohne Meldung übernehmen, die Grenzen (50 Zeilen je Objekt, 4.000 je Eintrag, 40.000 je Datei, 2.000 je Seite). Ein gelöschter Package-Body gilt als „ungültig geworden“, denn Oracle lässt Spezifikation und Aufrufer gültig, und eine eigene Art könnte eine ältere Version nicht lesen; bei einem Login, der nur einen Teil des Schemas sieht, wird er nicht gemeldet (dieser Zusatz: Vorschlag; wer `READ ANY TABLE` hat, gilt als „sieht alles“, auch wenn er Bodies nur über ein anderes Recht sieht). Der Rest ist ein Vorschlag, nicht bestätigt.

- **Eigenes DDL gehört zur Datenbank, nicht zur Verbindung** (`OwnDdlNotes`): Zwei Verbindungen zu einem Schema meldeten es einander als fremd. Jede hat ihren eigenen Zeitpunkt, bis zu dem ihre Prüfung verglichen hat. Dieselbe Datenbank heißt dieselbe Adresse (`OracleAddress.SameAs`): Ein TNS-Alias und Host/Port gelten als zwei. Zum Mitgenommenen gehören auch Fremdschlüssel, die einem umbenannten oder abgeschalteten Schlüssel folgen (gemessen, `ObjectStampTests`).
- **Sicht ist kein Schema:** Wechselt ein Login zwischen „sieht alles“ und „sieht einen Teil“, wird nur verglichen, was beide Male da war. Einzelne Rechte unterscheidet der Verlauf nicht, er sagt es dazu. Ein gesehener Stand von vor 3.84 kennt die Sicht noch nicht: Bei einem Lese-User gehen die Änderungen seitdem beim Update einmal still über. Ein Login mit reinen SELECT-Grants sieht in `ALL_OBJECTS` keine fremden Indizes: Eine Änderung nur an einem Index bewegt für ihn keinen Stempel und kommt mit der nächsten anderen.
- **Die Grenzen zählen gezeichnete Zeilen**, nicht Objekte.
