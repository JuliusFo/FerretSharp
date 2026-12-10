# ADR 0026: Links auf eine Tabellenansicht – `ferretsharp://` als neuer Eingang von außen

- Status: akzeptiert
- Datum: 2026-10-15
- Paket: WP-37 (Teil 2)

## Kontext

Der Nutzer will eine Ansicht weitergeben können – „schau dir diese Aufträge an“ im Chat oder in einem Ticket –, ohne dass der Empfänger Tabelle, Filter und Sortierung von Hand nachbaut. Ein Link ist der erste Eingang, über den **fremde Eingabe** FerretSharp steuert: Jede Webseite, Mail oder jedes Programm kann `ferretsharp://` aufrufen. Bisher kam alles, was FerretSharp tut, aus der eigenen Oberfläche.

Entscheidungen des Nutzers (2026-10-14, `docs/roadmap.md`): Ein Link enthält nie SQL und öffnet nur einen Tab; er öffnet im zuletzt aktiven Workspace der Verbindung, immer als neuer Tab, nach einer Bestätigung; Links dürfen auf Prod Werte enthalten – der Schlüssel markierter Zeilen immer, weitere Filterwerte mit einem Hinweis beim Kopieren; Link-Inhalte nie ins Log. Die Verbindung findet der Empfänger über den Namen, sonst über Adresse und Schema.

## Entscheidung

**Format** (`Core/Links/TableLink`): `ferretsharp://open?v=1&c=<Verbindung>&a=<Adresse>&s=<Owner>&t=<Tabelle>&f=<Spalte>,<Operator>,<Wert>…&o=<Spalte>,asc|desc&m=<Ansicht>`. Jeder Teil wird einzeln prozentkodiert, getrennt wird vor dem Dekodieren – so überleben Kommas, `&`, `=` und `#` in Werten. Operatoren und Ansichten als camelCase-Namen wie in den JSON-Dateien (stabil gegen Umsortieren der Enums). Die Adresse als Text, den `OracleAddress.Parse` zurückliest (EZConnect mit Service, Descriptor mit SID, sonst TNS-Alias). Nur aktive Filterzeilen; der Link auf markierte Zeilen ist ein Filter auf den durchgesetzten Primärschlüssel nach den Regeln des FK-Sprungs mehrerer Zeilen (`FkNavigation.KeyFilters`) – ROWIDs nicht, sie ändern sich mit Verschieben oder Export/Import und sind in einer anderen Datenbank andere. Das Filtermodell bleibt unverändert, also weiter als LINQ übersetzbar.

**Lesen als fremde Eingabe** (`TableLink.Parse`, wirft nie): Schema `ferretsharp`, Host `open`, Version (eine höhere heißt „aus einer neueren Version“), Owner und Tabelle Pflicht, Namen über `OracleIdentifier.Problem`, Operatoren nur als Namen (keine Zahlen), Anzahl der Werte je Operator wie in der Filterleiste, kein `;` in einer IN-Liste. Grenzen: 32.768 Zeichen, 50 Filter, 1.000 Werte, 200 Zeichen Verbindungsname. Danach geht der Link den normalen Weg: Spaltennamen prüft `QueryBuilder.Validate` gegen das Schema, Werte werden Bind-Variablen, gelesen wird auf dem Leseweg. Der Link kann nichts, was die Filterleiste nicht kann. Wie eine Vorlage wird er an die Tabelle des Empfängers angepasst, sobald ihre Struktur da ist (`FilterPresets.Fit`): Zeilen auf fehlenden Spalten deaktiviert, nicht mögliche Sortierungen weg.

**Immer bestätigen** (`LinkOpenDialog`): Tabelle, Filter, Sortierung, Ansicht und Verbindung, mit „wird zuerst verbunden“, wenn sie nicht offen ist; Fokus auf „Abbrechen“. Ohne diesen Schritt könnte ein Klick auf einer Webseite still eine Prod-Verbindung aufbauen. Mehrdeutig → Auswahl, nichts Passendes → Hinweis mit Name und Adresse aus dem Link, kein Öffnen. Ein abgebrochenes Passwort, ein neuer Fehler der Verbindung (Verbinden gescheitert, Verbindung verloren) oder der Wechsel zu einer anderen Verbindung verwirft den wartenden Link, damit er nicht später überraschend aufgeht. Passt nur der Name, obwohl der Link eine Adresse hat, sagt der Dialog das.

**Verbindung finden** (`LinkConnectionMatch`): Name **und** Adresse zuerst; sonst die Adresse (bei mehreren eingeengt auf die mit dem Schema des Links); der Name allein nur, wenn die Adresse nichts findet. Abweichend vom Wortlaut „Name, sonst Adresse“: Eine gleichnamige Verbindung eines Kollegen kann auf eine andere Datenbank zeigen – dann soll die Adresse gewinnen. Die Tabelle sucht der Empfänger nach Owner und Name, sonst nach Name im Schema seiner Verbindung (Test und Prod heißen oft verschieden), sonst als Synonym dieses Namens.

**Übergabe an die laufende Instanz** (`FerretSharp.App`, Windows-spezifisch hinter `LinkInbox`/`IProtocolRegistration`): Windows startet `"FerretSharp.exe" "%1"`. Nach dem Link zählt kein Argument mehr (`CommandLine.Effective`): Kämen Anführungszeichen unkodiert an, könnte ein Link sonst eigene Optionen wie `--update-source=` oder `--data-dir=` mitbringen; Optionen davor (Start von Hand, E2E mit `--data-dir`) bleiben. Hält schon eine Instanz den Datenordner (`InstanceLock`, WP-32), schickt der zweite Start den Link über eine **Named Pipe je Datenordner** (Name aus dem Hash des Pfads) mit `PipeOptions.CurrentUserOnly` – nur Prozesse desselben Windows-Benutzers können schreiben – und holt das Fenster nach vorn. Der Sender schickt höchstens ein Zeichen mehr, als ein Link haben darf (`TableLink.ForTransfer`) – auf die Grenze gekürzt, könnte ein zu langer Link als ein anderer, gültiger gelesen werden. Die laufende Instanz liest höchstens eine Nachricht je Verbindung mit Zeitgrenze und legt sie in die `LinkInbox`; die Shell zeigt den neuesten Link zur Bestätigung. Ein Neustart (Update, Grafik) startet ohne den Link (`CommandLine.Restart`).

**Registrierung** unter `HKCU\Software\Classes\ferretsharp` (nur der eigene Benutzer, keine Adminrechte): in den Velopack-Hooks bei Installation; bei einem Update nur, wenn noch nichts registriert ist (eine in den Einstellungen gewählte Kopie bleibt); bei der Deinstallation entfernt, wenn sie auf diese Kopie zeigt. Portable Kopien und eigene Builds registrieren in Einstellungen › Verbindung („Links (ferretsharp://)“), dort auch Übernehmen und Entfernen.

**Log und Prod:** Weder Pipe noch Dialog loggen den Link oder seine Werte, nur die Länge bzw. den Namen der eigenen Verbindung. Beim Kopieren eines Links mit Filterwerten von Prod nennt der Hinweis die Werte; der Link auf markierte Zeilen (nur Schlüssel) kommt ohne Hinweis.

## Konsequenzen

- Ein Link ist so mächtig wie die Filterleiste und nicht mehr; ein neuer Eingang von außen (z. B. ein Link, der SQL ausführt) bräuchte ein eigenes ADR. Die Lese- und Schreibsperren (ADR 0006) bleiben unberührt.
- Links tragen Werte in Chat-Verläufe und Tickets – auf Prod nur mit Hinweis beim Kopieren, das Weitergeben bleibt Sache des Nutzers.
- Ein zweiter Start mit anderem `--data-dir` ist eine andere Pipe; ein Link öffnet immer in der Instanz des Standard-Datenordners (Windows startet ohne Argumente außer dem Link).
- Die Registrierung ist Windows-spezifisch; Core und UI kennen nur `TableLink`, `LinkInbox` und `IProtocolRegistration`.

## Nachtrag (2026-10-15, nach 3.35.0): https-Weiterleitung

**Anlass:** Teams und Azure DevOps machen nur bekannte Adressarten klickbar (`https`, `mailto` …); ein `ferretsharp://`-Link blieb dort Text. In der Adresszeile von Firefox und Chrome ging er.

**Entscheidung des Nutzers:** eine statische Weiterleitungsseite auf GitHub Pages, der Link-Inhalt hinter `#`; „Link kopieren“ legt die https-Form ab.
- **Form:** `https://juliusfo.github.io/FerretSharp/open/#v=1&c=…` (`TableLink.WebPage`, `ToWebUri`) – nach `#` dieselben Parameter wie in `ferretsharp://open?…`. Die Seite (`pages/open/index.html`) prüft sie gegen genau die Zeichen, die FerretSharp schreibt (Buchstaben, Ziffern, `- . _ ~ , +`, `%XX`; einbuchstabige Schlüssel, höchstens 32.768 Zeichen), und öffnet dann `ferretsharp://open?` + diesen Teil – automatisch und über einen Knopf. Sonst „kein FerretSharp-Link“. Danach der gewohnte Weg: Rückfrage des Browsers, Bestätigung in FerretSharp, `TableLink.Parse` als fremde Eingabe. Die Seite kann also nichts, was ein `ferretsharp://`-Link nicht kann.
- **Werte bleiben im Browser:** Den Teil nach `#` schickt der Browser nie an einen Server (lokal geprüft: der Server sieht nur `GET /open/`), die Seite zeigt nichts davon an, lädt nichts nach (CSP `default-src 'none'`, Skript und Style nur per Hash) und sendet keinen Referrer. Er steht aber im Browserverlauf des Empfängers.
- **Safe Links:** Schreibt Microsoft Defender in Teams oder Outlook Links um, geht die ganze Adresse samt `#`-Teil zur Prüfung an Microsoft – für Links mit Werten von Prod wie das Kopieren selbst (Hinweis beim Kopieren) Sache des Nutzers.
- **Hosting:** Workflow `.github/workflows/pages.yml` veröffentlicht nur den Ordner `pages/` (bei Änderungen darin auf `main`). Eine Seite ohne Server-Logik, keine Abhängigkeit für FerretSharp selbst: `ferretsharp://`-Links und die Registrierung bleiben wie oben, die Seite ist nur der Weg aus Chats und Tickets. Geht GitHub Pages weg oder zieht die Seite um, ändern sich `TableLink.WebPage` und alte Links zeigen ins Leere; der `#`-Teil eines alten Links lässt sich dann von Hand hinter `ferretsharp://open?` setzen.
- `LinkPageTests` halten Seite und Core zusammen: Präfix, Grenze, CSP-Hashes, kein nachgeladenes Element, und die Prüfung der Seite (als .NET-Regex) lässt jeden von FerretSharp geschriebenen Link durch.

## Nachtrag (2026-10-15, 3.35.4): Verbindung selbst wählen

Wunsch des Nutzers: Passt keine Verbindung, endete der Dialog bisher bei „Keine deiner Verbindungen passt“ – bei Links von Kollegen der Normalfall, wenn deren Verbindung anders heißt und unter einer anderen Adresse liegt (TNS-Alias statt Host:Port, anderer Hostname über das VPN). Außerdem soll sich ein Link bewusst auf einer anderen Verbindung öffnen lassen (dieselbe Anwendung in einer anderen Umgebung).
- **Entscheidung:** Der Dialog bietet in jedem Fall die eigene Wahl: ohne Treffer gleich die Liste aller Verbindungen (Suche, Gruppen wie die Verbindungsliste), bei einem Treffer „Ändern…“, bei mehreren Kandidaten „Andere Verbindung…“. Oben stehen „Vorschläge“: die passenden Verbindungen, dann die mit dem Schema des Links (`LinkConnectionMatch.Suggestions`). Die Liste steht im Dialog selbst (kein Popover über dem Modal).
- **Sicherheit unverändert:** Nichts wird von selbst gewählt – ohne Treffer bleibt „Öffnen“ gesperrt, bis der Nutzer eine Verbindung anklickt; der Fokus bleibt auf „Abbrechen“. Die Wahl trifft der Nutzer im Bestätigungsdialog, der Link öffnet weiter nur einen lesenden Tab. Kein zusätzlicher Prod-Hinweis: die Art (DEV/TEST/PROD) steht an jeder Verbindung.
- **Hinweis:** Öffnet der Link auf einer Verbindung, auf die er nicht zeigt (weder Treffer noch Kandidat), nennt der Dialog dessen Verbindung und Adresse daneben; die Warnung „nur über den Namen gefunden“ gilt nur, solange dieser Treffer das Ziel ist (`LinkTargetChoice`).
- **Nicht gemacht (Backlog):** Die Zuordnung „Links mit Verbindung X → meine Verbindung Y“ merken.

## Nachtrag (2026-10-16, WP-50): Filtergruppen im Link

Filterzeilen können seit WP-50 in Gruppen stehen (ODER, NICHT). Ein älteres FerretSharp, das die Gruppe nicht kennt, würde ihre Zeilen still mit UND verknüpfen und andere Zeilen zeigen.
- **Form:** Eine Zeile einer Gruppe steht als `g` statt `f`, vorn Id und Art der Gruppe: `g=1,any,KBEZ,equals,NA`, `g=2,none,STATUS,isNull`. Die erste Zeile einer Gruppe bestimmt ihre Art. Ausgeschaltete Gruppen gehen wie ausgeschaltete Zeilen nicht in den Link.
- **Version:** Ein Link mit Gruppen hat `v=2`; ein älteres FerretSharp lehnt ihn als „aus einer neueren Version“ ab, statt ihn falsch zu lesen. Ein Link ohne Gruppen bleibt `v=1` und öffnet sich überall wie bisher. Die Weiterleitungsseite lässt beide durch (gleiche Zeichen, einbuchstabige Schlüssel).
- Grenzen wie bisher: höchstens 50 Zeilen (`f` und `g` zusammen) und 1000 Werte.

## Nachtrag (2026-10-17, R6a, Gesamt-Review 3.40.0)

- **Abgeschnittene Links (A26):** Ein Link, der unterwegs gekürzt wurde (Mail als reiner Text, Ticketfeld), las sich als anderer gültiger Link – ein Wert gekürzt, eine IN-Liste ohne ihre letzten Werte. Seit 3.40.1 steht direkt nach `v` ein `n` mit der Zahl der folgenden Parameter, am Ende `e=1`. Hat ein Link `n` und stimmt die Zahl nicht oder fehlt das Ende, heißt er „unvollständig“. Ein Link ohne `n` stammt aus einer älteren Version und öffnet sich wie bisher; ältere Versionen ignorieren `n` und `e`, die Version bleibt deshalb 1 bzw. 2. Die Weiterleitungsseite lässt beide durch.
- **Ein Link zur Zeit (A25):** Ein neuer Link tauschte den Inhalt des offenen Bestätigungsdialogs aus – ein Klick auf „Öffnen“ öffnete womöglich nicht den gelesenen. Neue Links warten, bis der Dialog beantwortet ist; danach erscheint der neueste.
- **Die Weiterleitungsseite als Vertrauensanker (SE-4, Entscheidung des Nutzers):** Der Teil nach `#` geht nie an einen Server, wird aber vom JavaScript der Seite `juliusfo.github.io` gelesen. Wer das GitHub-Konto oder `pages/` übernimmt, könnte die Filterwerte aller geklickten Links mitlesen. Das Konto wird deshalb nie umbenannt oder aufgegeben (der Name würde neu vergebbar), und `pages/` gilt so viel wie der Update-Kanal, über den dieselbe Übernahme ohnehin Code ausführen ließe. Kein Zwang zur `ferretsharp://`-Form für Werte von Prod: Die https-Form ist der Grund, warum Links in Teams und Jira klickbar sind.

## Nachtrag (2026-12-10): Landingpage auf demselben Origin

**Wunsch des Nutzers:** eine eigene Website für FerretSharp, auch auf Deutsch (Kollegen, die nicht so gut Englisch können).
- **Form:** `pages/index.html` (Englisch) und `pages/de/index.html` (Deutsch), zwei statische Seiten mit Umschalter als Link, `hreflang`/`canonical`, keine Weiterleitung nach Browsersprache. Inhalt aus dem README (Highlights, Sicherheit, Loslegen), die deutsche Seite erklärt dazu das Umstellen der App auf Deutsch; die ausführliche Feature-Liste bleibt Englisch und ist verlinkt.
- **Vorschlag (nicht bestätigt):** Die Landingpage teilt den Origin `juliusfo.github.io` mit der Weiterleitungsseite, die die Filterwerte jedes geklickten Links liest. Deshalb läuft auf ihr kein Skript und sie lädt nichts von anderswo: CSP `default-src 'none'; style-src` (Hash); `img-src 'self'; base-uri 'none'; form-action 'none'` als erstes Element nach dem schlichten Kopf, kein Referrer. Hell/Dunkel nur über `prefers-color-scheme`, auch für den Link aufs große Bild (zwei Links, einer per CSS ausgeblendet).
- **Vorschlag (nicht bestätigt):** Die Screenshots bleiben an einer Stelle: `pages.yml` kopiert `docs/images/*.png` und `tools/icon/ferretsharp-256.png` beim Veröffentlichen nach `pages/img/` (lokal gitignoriert) und läuft auch bei Änderungen dort. Damit ist **jede PNG auf oberster Ebene von `docs/images/` öffentlich auf Pages** – sie ist es im Repo ohnehin. Ein Symlink unter den kopierten Bildern bricht den Lauf ab (`cp` folgte ihm), der Checkout legt kein Token ab.
- `LinkPageTests.The_landing_pages_run_no_script_and_load_only_their_own_images` hält das fest: Kopf vor der CSP, genaue Policy samt Hash, kein Skript und keine Inline-Handler, `<link>` nur auf die Seite selbst oder das Icon, jede Quelle nur `img/*.png`, und `img/` nur, was die `cp`-Zeile kopiert.
