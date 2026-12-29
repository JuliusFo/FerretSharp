# R38 Fehler und Tests nach dem Tiefen-Review der Schemaobjekte → Release (offen)
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.86.0-schema-objects.md`), Schwerpunkt Schema-Verlauf und Hintergrundprüfung (WP-120), 2026-12-29, Branch `wp/r38-review-schema-objects`, im Auto-Modus: Was Geschmackssache war, steht unten als Vorschlag.

## Was gebaut wurde
- **Rechte sind keine Änderung (A1):** Wechselt, ob der Login alles sieht (`SchemaSnapshot.Partial`), werden nur die Objekte verglichen, die beide Male da waren (`SinceLastVisit.InSameSight`), im Verlauf wie im Chip. Sieht er nur einen Teil, sagt ein Hinweis unter dem Eintrag, dass „entfernt“ und „neu“ auch ein Recht sein können.
- **Eigenes DDL (A2, A3, A7–A10):** `OwnDdlNotes` merkt es je Datenbank, mit dem Schema des Logins, über den es lief. Verbraucht wird nichts mehr: Je Verbindung sagt ein Zeitpunkt, was ihre letzte Prüfung schon verglichen hat, getrennt für Struktur und PL/SQL. Notiert wird auch bei offenem Ausgang und bei ausgeschalteter Einstellung. Fremdschlüssel, die einem eigenen Schlüssel nur folgen, sind eigene.
- **C#-Modell (A4):** Der Dienst hört dem Modell zu, solange die Verbindung steht. Behobenes zählt nicht mehr und zählt neu, wenn es wiederkommt. Ein angesehener Bericht weicht nur etwas Neuem.
- **Offene Ansichten (A5):** `SchemaFollower` sagt PL/SQL-Tab, Synonym- und Rechteliste, dass das Schema neu gelesen wurde; verborgen lesen sie erst beim Zeigen, nach eigenem DDL nur einmal.
- **Grenzen des Verlaufs (A6):** Es zählen gezeichnete Zeilen: 50 je Objekt, 4.000 je Eintrag, 40.000 je Datei, 2.000 je Seite des Dialogs. Was fehlt, wird gezählt genannt; die Suche sagt, wenn Einträge unvollständig sind (A16).
- **Weniger Arbeit (A19–A22):** Nach einem kurzen Abbruch wird die Struktur nicht neu geschrieben, berechnete Eigenschaften der Spalten gar nicht. Der Dialog liest die Datei einmal und dann nur für einen neuen Eintrag (`HistoryVersion`). Läuft das Lesen der Struktur in die Grenze, verdoppelt sich der Abstand bis zum 16-Fachen.
- **Kleineres:** Nachholen eines nicht geschriebenen Eintrags bei jeder Prüfung (A11); liegen gebliebene Cache-Dateien werden beim Löschen genannt (A12); nichts aufheben für eine gelöschte Verbindung (A13); mehrfach Passiertes steht unter „neu“ und im Verlauf (A15); „geändert“ sagt, was (A17); eine während des Lesens gelöschte Tabelle ist weg statt leer (A18); A23, A24.

## Tests
- 70 Probetests aus Teil C, dazu Tests für jeden Fix.
- **Entfernt:** `Switched_off_it_reads_nothing` (steckt in `Switched_on_later_an_open_connection_gets_its_turn`).
- **Wacklig (C11):** `A_run_cancelled_by_closing_the_tab_is_said` gab das Statement frei, bevor der Abbruch angekommen war. Jetzt endet es nur durch ihn.

## Geprüft
GEPRUEFT

## Abweichungen vom Review
- **A1:** ein Hinweis je Eintrag statt eigener Wörter an jeder Zeile.
- **A19:** Geschrieben wird weiter, wenn die Prüfung den Stand bestätigt hat; nur der übernommene Stand eines Neuverbindens bleibt liegen.
- **A22:** Der Abstand wächst nur nach der Zeitgrenze, nicht nach einem Fehler: Der Verlust einer Verbindung sagt nichts über ihre Geschwindigkeit.
- **A5:** Der PL/SQL-Tab liest nach einem DDL aus seinen eigenen Ansichten zweimal; das erste Lesen bricht ab.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **A6:** die vier Grenzen. Alternative: Zeilen erst beim Aufklappen eines Objekts zeichnen.
- **A1:** Beim Wechsel der Sicht gehen Objekte, die nur einmal sichtbar waren, ohne Meldung in den Stand über. Alternative: ein eigener Eintrag „Sicht geändert“.
- **A2:** Eigenes DDL gilt bis zum Beenden der App, höchstens 10.000 Einträge. Eine Verbindung, die erst danach wieder prüft, zeigt es als fremdes.
- **A4:** Ein behobener und wiedergekommener Eintrag des Modells zählt erneut.

## Offen (siehe Review)
A14: Ein gelöschter Package-Body wird nicht gemeldet. Grenzen, Invarianten und Blickwinkel in `flows.md` sind nicht bestätigt.
