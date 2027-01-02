# Fix: Anmeldung je Konto, Neuverbinden nach dem Ruhezustand, gelöschter Package-Body → Release (offen)
Drei Entscheidungen des Nutzers (2026-12-29) zu offenen Punkten aus [R37](r37-review-connection-sessions.md) (A9, A15) und [R38](r38-review-schema-objects.md) (A14).

## Was gebaut wurde
- **A9, je Konto:** Eine abgelehnte Anmeldung gilt für Adresse (`OracleAddress.SameAs`), User (wie Oracle ihn liest) und Passwort, nicht mehr für die Verbindung. Das Passwort steht dafür nur als Hash mit einem Schlüssel des Laufs im Speicher. Wer dasselbe Konto mit einem anderen Passwort gespeichert hat, darf es versuchen.
- **A9, wer vorgeht:** Nur das Gedächtnis zu ändern hätte nicht gereicht: Nach einem Verlust verbinden sich alle Verbindungen eines Kontos im selben Moment neu, jede mit einem Login vor der ersten Ablehnung. Beim Verbinden von selbst geht deshalb eine vor (`ConnectionManager.LogInInTurnAsync`), die anderen warten auf ihre Antwort. Ging es gut, folgen sie nebeneinander; antwortete nichts, scheitern sie ebenso und versuchen es nach der Pause wieder; sonst geht die nächste vor. Dasselbe gilt, wenn das Keep-alive stille Explorer-Sessions ersetzt.
- **A15:** `AutoReconnect` merkt an der Uhr, dass der Rechner schlief: Es geht über eine Minute später weiter als geplant. Dann beginnen die zehn Minuten und die kurzen Pausen neu. Nicht über das Ereignis des Aufwachens (`PowerModes.Resume`): Es kann erst kommen, wenn der erste Versuch schon gescheitert ist.
- **A14:** Fehlt der Body eines Packages, das vorher gültig war, gilt es als „jetzt ungültig“ (`SinceLastVisit.PlSqlChanges`). Kommt er wieder, ist das keine Neuigkeit, wird aber übernommen, sonst fiele das nächste Löschen nicht auf.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **A14 bei Teilsicht:** Sieht der Login nur einen Teil des Schemas, wird ein fehlender Body nicht gemeldet; es kann auch ein entzogenes Recht sein. Alternative: melden, mit dem Hinweis auf Rechte. Bekannte Lücke: Wer `SELECT ANY TABLE` oder `READ ANY TABLE` hat, gilt als „sieht alles“, auch wenn er Bodies nur über ein anderes Recht sieht; wird ihm das entzogen, erscheinen Packages fälschlich als ungültig (nicht gemessen).

## Geprüft
- **Gemessen (Oracle 23.26, `ObjectStampTests`):** Nach `DROP PACKAGE BODY` bewegt sich nur der Stempel des Bodys, Spezifikation und Aufrufer bleiben gültig.
- **Nicht geprüft:** ein echter Ruhezustand und mehrere Verbindungen zu einem Konto an der laufenden App (nur im Test, mit gestellter Uhr und nachgebauter Datenbank).

## Nachtrag: Code-Review (2027-01-02)
Ein eigener Reviewer am Stand `153b8919`: 0 S, 2 M, 8 K, dazu ein älterer Fehler. Entscheidung des Nutzers: „Alle“, damit ist auch bestätigt, dass je Konto eine Verbindung vorgeht.
- **1, M – behoben:** Scheiterte die erste am Netz, gingen alle Wartenden zugleich los; kam das VPN dabei hoch, zählte jede einen Fehlversuch. Sie übernehmen jetzt den Fehler; wird die erste abgebrochen, rückt eine nach.
- **2, M – behoben:** Das Keep-alive ersetzt stille Explorer-Sessions aller Verbindungen zugleich, am Vortritt vorbei. Er gilt jetzt auch dort (`OwnSession.OpenAsync`, `inTurn`), nicht für Workspaces und Lese-Sessions: Sie öffnen erst, wenn jemand sie braucht.
- **3, K – behoben:** Derselbe TNS-Alias aus zwei `tnsnames.ora` galt als ein Konto.
- **4, K – behoben:** Ein eingetipptes falsches Passwort blieb bei Verbindungen stehen, die nur von der Ablehnung erfuhren.
- **5, K – behoben:** Profil und Passwort wurden vor dem Warten gelesen; das Warten ist jetzt ein eigener Schritt der Anzeige.
- **6, K – Kommentar und Logtext berichtigt:** Ein Versuch über 3 min (großes Schema ohne Cache) gilt als Ruhezustand. Folge sind nur einige Versuche mehr.
- **7, K – behoben:** „bis 10 min nach dem Verlust“ nennt auch das Aufwachen.
- **8, K – als Lücke notiert** (siehe oben, ADR 0078), Verdacht, nicht nachgestellt.
- **9, K – behoben:** ADR 0005 und 0067 nannten noch „je Verbindung“.
- **10, K – Kommentar eingeschränkt:** Ein Package nur aus Konstanten und Typen braucht keinen Body.
- **11, vorher schon da – behoben:** Gelang ein später Login mit dem alten Passwort, wurde das inzwischen eingetippte, nie geprüfte gespeichert.

Durchgang 2 am Stand `4ff6d46d`: 0 S, 1 M (nur ein Test), 1 K. Entscheidung des Nutzers: „Beheben und mergen“. Diese letzten Fixes hat niemand unabhängig geprüft.
- **12, M – behoben:** Der Test zu 2 war unter Last wacklig: Er spulte wiederholt vor, und auf derselben Uhr lief die Grenze des ersten Öffnungsversuchs ab.
- **13, K – behoben:** Rückten mehrere nacheinander vor, stand der Schritt des Wartens mehrfach in der Anzeige.
