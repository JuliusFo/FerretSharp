# Fix: Anmeldung je Konto, Neuverbinden nach dem Ruhezustand, gelöschter Package-Body → Release (offen)
Drei Entscheidungen des Nutzers (2026-12-29) zu offenen Punkten aus [R37](r37-review-connection-sessions.md) (A9, A15) und [R38](r38-review-schema-objects.md) (A14).

## Was gebaut wurde
- **A9, je Konto:** Eine abgelehnte Anmeldung gilt für Adresse (`OracleAddress.SameAs`), User (wie Oracle ihn liest) und Passwort, nicht mehr für die Verbindung. Das Passwort steht dafür nur als Hash mit einem Schlüssel des Laufs im Speicher. Wer dasselbe Konto mit einem anderen Passwort gespeichert hat, darf es versuchen.
- **A9, wer vorgeht:** Nur das Gedächtnis zu ändern hätte nicht gereicht: Nach einem Verlust verbinden sich alle Verbindungen eines Kontos im selben Moment neu, jede mit einem Login vor der ersten Ablehnung. Beim Verbinden von selbst geht deshalb eine vor (`ConnectionManager.FirstLoginAsync`), die anderen warten auf ihre Antwort. War es das Netz oder ging es gut, folgen sie nebeneinander.
- **A15:** `AutoReconnect` merkt an der Uhr, dass der Rechner schlief: Es geht über eine Minute später weiter als geplant. Dann beginnen die zehn Minuten und die kurzen Pausen neu. Nicht über das Ereignis des Aufwachens (`PowerModes.Resume`): Es kann erst kommen, wenn der erste Versuch schon gescheitert ist.
- **A14:** Fehlt der Body eines Packages, das vorher gültig war, gilt es als „jetzt ungültig“ (`SinceLastVisit.PlSqlChanges`). Kommt er wieder, ist das keine Neuigkeit, wird aber übernommen, sonst fiele das nächste Löschen nicht auf.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **Vorgehen je Konto:** gilt nur beim Verbinden von selbst, nicht für „Verbinden“ des Nutzers. Über ein stilles VPN warten die anderen bis zu 43 s länger. Alternative: alle zugleich, dann zählt nach einem Passwortwechsel jede Verbindung einen Fehlversuch.
- **A14 bei Teilsicht:** Sieht der Login nur einen Teil des Schemas, wird ein fehlender Body nicht gemeldet; es kann auch ein entzogenes Recht sein. Alternative: melden, mit dem Hinweis auf Rechte.

## Geprüft
- **Gemessen (Oracle 23.26, `ObjectStampTests`):** Nach `DROP PACKAGE BODY` bewegt sich nur der Stempel des Bodys, Spezifikation und Aufrufer bleiben gültig.
- **Nicht geprüft:** ein echter Ruhezustand und mehrere Verbindungen zu einem Konto an der laufenden App (nur im Test, mit gestellter Uhr und nachgebauter Datenbank).
