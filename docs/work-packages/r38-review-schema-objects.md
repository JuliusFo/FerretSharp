# R38 Fehler und Tests nach dem Tiefen-Review der Schemaobjekte → Release (offen)
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.86.0-schema-objects.md`), Schwerpunkt Schema-Verlauf und Hintergrundprüfung (WP-120), 2026-12-29, Branch `wp/r38-review-schema-objects`, im Auto-Modus: Was Geschmackssache war, steht unten als Vorschlag.

## Was gebaut wurde
- **Rechte sind keine Änderung (A1):** Wechselt, ob der Login alles sieht (`SchemaSnapshot.Partial`), werden nur die Objekte verglichen, die beide Male da waren (`SinceLastVisit.InSameSight`), im Verlauf wie im Chip. Sieht er nur einen Teil, sagt ein Hinweis unter dem Eintrag, dass „entfernt“ und „neu“ auch ein Recht sein können.
- **Eigenes DDL (A2, A3, A7–A10):** `OwnDdlNotes` merkt es je Datenbank, mit dem Schema des Logins, über den es lief. Verbraucht wird nichts mehr: Je Verbindung sagt ein Zeitpunkt, was ihre letzte Prüfung schon verglichen hat, getrennt für Struktur und PL/SQL. Notiert wird auch bei offenem Ausgang und bei ausgeschalteter Einstellung. Fremdschlüssel, die einem eigenen Schlüssel nur folgen, sind eigene.
- **C#-Modell (A4):** Der Dienst hört dem Modell zu, solange die Verbindung steht. Behobenes zählt nicht mehr und zählt neu, wenn es wiederkommt. Ein angesehener Bericht weicht nur etwas Neuem.
- **Offene Ansichten (A5):** `SchemaFollower` sagt PL/SQL-Tab, Synonym- und Rechteliste, dass das Schema neu gelesen wurde; verborgen lesen sie erst beim Zeigen, nach eigenem DDL nur einmal.
- **Grenzen des Verlaufs (A6):** Es zählen gezeichnete Zeilen: 50 je Objekt, 4.000 je Eintrag, 40.000 je Datei, 2.000 je Seite des Dialogs. Was fehlt, wird gezählt genannt; die Suche sagt, wenn Einträge unvollständig sind (A16).
- **Weniger Arbeit (A19–A22):** Nach einem kurzen Abbruch, ohne dass sich etwas bewegt hat, wird die Struktur nicht neu geschrieben, berechnete Eigenschaften der Spalten gar nicht. Der Dialog liest die Datei einmal und dann nur für einen neuen Eintrag (`HistoryVersion`). Läuft das Lesen der Struktur in die Grenze, verdoppelt sich der Abstand bis zum 16-Fachen.
- **Kleineres:** Nachholen eines nicht geschriebenen Eintrags bei jeder Prüfung (A11); liegen gebliebene Cache-Dateien werden beim Löschen genannt (A12); nichts aufheben für eine gelöschte Verbindung (A13); mehrfach Passiertes steht unter „neu“ und im Verlauf (A15); „geändert“ sagt, was (A17); eine während des Lesens gelöschte Tabelle ist weg statt leer (A18); A23, A24.

## Tests
- 70 Probetests aus Teil C, dazu Tests für jeden Fix.
- **Entfernt:** `Switched_off_it_reads_nothing` (steckt in `Switched_on_later_an_open_connection_gets_its_turn`).
- **Wacklig (C11):** `A_run_cancelled_by_closing_the_tab_is_said` gab das Statement frei, bevor der Abbruch angekommen war. Jetzt endet es nur durch ihn.

## Geprüft
- **Gegenprobe:** jeden Fix einzeln zurückgenommen, 72 Fälle. Jeder wird jetzt gefangen, bis auf zwei sehr schmale Fenster: dass ein überholter Modellstand noch übernommen wird (`TakeAsync`) und dass der gesehene Stand unter der Adresse des vorigen Eintrags gespeichert wird (A23, zweiter Teil).
- **Gemessen (Oracle 23.26, `ObjectStampTests`):** Umbenennen der Schlüsselspalte und `DISABLE PRIMARY KEY CASCADE` ändern die Kindtabelle, sie gilt jetzt als eigene; eine Tabelle, die zwischen zwei Abfragen der Struktur gelöscht wird, ist weg.
- **An der laufenden App (eigene Instanz, eigener Container):** Von außen angelegte, umbenannte und gelöschte Objekte und eine Tabelle mit 70 neuen Spalten stehen im Dialog, 50 davon mit „… und 20 weitere“. Die Suche nennt unvollständige Einträge. Ein offener PL/SQL-Tab zeigte nach „Schema neu laden“ den neuen Quelltext und die Fehlerzahl. Dabei fiel auf, dass ein langer Eintrag oben und unten stand; behoben.
- **Nicht geprüft:** echte Maus (bedient per CDP), der Dialog mit einem wirklich nachts neu eingespielten Schema, der Verlauf eines Logins mit reinen SELECT-Grants (nur im Test).

## Abweichungen vom Review
- **A1:** ein Hinweis je Eintrag statt eigener Wörter an jeder Zeile.
- **A19:** Das gilt nur, solange die App läuft; nach einem Start schreibt die erste Prüfung den Stand einmal.
- **A22:** Der Abstand wächst nur nach der Zeitgrenze, nicht nach einem Fehler: Der Verlust einer Verbindung sagt nichts über ihre Geschwindigkeit.
- **A5:** Der PL/SQL-Tab liest nach einem DDL aus seinen eigenen Ansichten zweimal; das erste Lesen bricht ab.

## Im Auto-Modus gebaut, vom Nutzer bestätigt (2026-12-29)
- **A6:** die vier Grenzen. Alternative: Zeilen erst beim Aufklappen eines Objekts zeichnen.
- **A1:** Beim Wechsel der Sicht gehen Objekte, die nur einmal sichtbar waren, ohne Meldung in den Stand über. Alternative: ein eigener Eintrag „Sicht geändert“.
- **A2:** Eigenes DDL gilt bis zum Beenden der App, höchstens 10.000 Einträge. Eine Verbindung, die erst danach wieder prüft, zeigt es als fremdes.
- **A4:** Was das Modell über eine Tabelle meldet, die der Nutzer eben hier geändert hat, zählt nicht. Ein behobener und wiedergekommener Eintrag des Modells zählt erneut.

## Entscheidungen des Nutzers (2026-12-29)
- **A14:** Ein gelöschter Package-Body wird als „ungültig geworden“ gemeldet. Gebaut: [fix-login-account-sleep-body](fix-login-account-sleep-body.md).
- Grenzen, Invarianten und Blickwinkel des Ablaufs in `flows.md` sind bestätigt.

## Nachtrag: Code-Review (2026-12-29)
Ein eigener Reviewer am Stand `85b31a1f`: 0 S, 4 M, 10 K. Alle behoben (Auto-Modus).
- **M1:** Mit C#-Modell zählte eigenes DDL über den Modellbericht doch im Chip („Tabelle ohne Entity“), eine Folge von A4.
- **M2:** Nach einem Verbinden aus dem Cache verpasste eine verborgene Ansicht das erste DDL. `SchemaCache.Reads` zählt jetzt die Lesungen, außer der Prüfung des Caches.
- **M3:** A19 wirkte im Normalfall nicht (nichts bewegt).
- **M4:** Ein neuer Test war wacklig.
- **K1:** „Ältere“ tat bei langen Einträgen einige Klicks lang nichts; jede Seite hat jetzt mindestens einen Eintrag mehr, und auch „neu“ ist nach Zeilen begrenzt.
- **K2:** Dieselbe Datenbank wird mit `OracleAddress.SameAs` erkannt, also ohne Groß- und Kleinschreibung.
- **K3:** Bei einem Login mit Teilsicht bleibt eigenes DDL an Tabellen stehen, wenn die Stempel „nichts bewegt“ sagen.
- **K4:** DDL, das die Datenbank nie erreicht hat, wird nicht notiert. Bleibt der Ausgang wirklich offen, gilt ein gleichzeitig von anderen gelöschter Trigger derselben Tabelle als eigener; hingenommen.
- **K5:** Ein langer Eintrag aus 3.86 wird gekürzt, statt alles Ältere zu verdrängen.
- **K6–K10:** Der verdoppelte Abstand bleibt nach einem Verbindungsverlust; „wieder gültig“ wird auch nach einem Neuverbinden gespeichert; toter Code; Protokoll und ADR ergänzt.

Durchgang 2 am Stand `9c92f290`: 0 S, 0 M, 4 K, drei behoben. Diese letzten Fixes hat niemand unabhängig geprüft.
- **K11:** Ein Build zwischen dem DDL und dem Lesen des Schemas machte eigenes DDL über den Modellbericht wieder zur Neuigkeit.
- **K12:** Bei Teilsicht verbrauchte eine Prüfung, die nur PL/SQL las, das eigene DDL an Tabellen.
- **K13:** Ein Stand, den die gesperrte Datei nicht nahm, wurde beim Neuverbinden nicht nachgeholt (`_inFile`).
- **K14, hingenommen:** Lässt sich die Session eines Workspaces nicht öffnen, gilt das DDL als vielleicht gelaufen.
