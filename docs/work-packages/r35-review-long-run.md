# R35 Fehler, Tests und Doku nach dem Tiefen-Review des Dauerbetriebs → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-long-run.md`) mit klarem Nutzen und überschaubarem Eingriff, 2026-12-27. Branch `wp/r35-review-long-run`.

## Was gebaut wurde
- **Verborgene Tabs (LB1):** `ShellState.ReloadTableTabs` setzt für Tabs, die niemand sieht, denen kein anderer Tab folgt und die nichts Ausstehendes oder Geschriebenes haben, nur `TableTab.ReloadDue`. `TabView` schickt den Befehl nach, sobald der Tab gezeigt wird; der Detailbereich hört damit wie bisher mit. Der Weg ist ein anderer als `RowsStale` (verknüpfter Tab): Hier wird an Ort und Stelle gelesen, nicht von vorn.
- **Ein Export je Projekt (LB2):** `ModelCache.EnterAsync` lässt je Verknüpfung einen hinein. Wer dran ist, fragt den Cache noch einmal; scheitert der Export, gilt der Fehler für alle, die gewartet haben; „Neu laden“ und „Neu bauen“ warten auf niemanden.
- **Minimiert (LB5):** `dom.js watchVisibility` meldet, dass die Seite verborgen ist (`MinimizedPage` tut das beim Minimieren). `ServerLoadService` ruht, wenn das für alle Fenster mit der Seite gilt, und schaut beim Zurückholen sofort. Nach 5 min in Ruhe schließt er die Session.
- **Takte (LB6, LB7, LB8, LB11):** siehe Review.
- **Monaco (LM1):** `monaco.js` merkt sich je Editor, was Monaco daneben registriert, und gibt es in `destroy` frei. `editor.addCommand` gibt nichts zurück, deshalb `registerCommand` und `addKeybindingRules`; der eigene Context-Key bleibt.
- **Speicher (LM2, LM3, LM9):** `ClosedTab.Tab` nur noch für Tabellen-Tabs, `ModelTableSignatures` als SHA-256, der SQL-Verlauf im Tab nur bei offenem Panel.

## Gemessen (eigene Testinstanz)
- **Monaco-Editoren im Speicher der Seite** nach acht SQL-Tabs, geöffnet und geschlossen, nach zwei Speicherbereinigungen: **vorher 11 (zwei davon offen), nachher 3.**
- **UPDATE bei verborgenem Tab:** 0 Lesevorgänge nach dem Statement, 1 beim Zeigen, 0 beim nächsten Zeigen.
- **Tasten nach dem Umbau, per CDP:** Enter wendet die Bedingung an, Shift+Enter bricht um, Shift+Alt+F formatiert.
- **Nicht gemessen:** der Speicherbedarf insgesamt, die Zahl der Hilfsprozesse nach einem echten Build, die Serverlast in einem minimierten Fenster (nur Test).

## Nachtrag: Code-Review
Ein eigener Reviewer, Durchgang 1 am Stand `def337d5`: 0 S, 4 M, 5 K. Alles behoben.
- **M: Die Serverlast konnte bis zum Neustart ruhen,** wenn das Fenster genau beim Verlassen der Seite minimiert wurde. Es zählen nur noch Seiten, die gezeigt sind.
- **M: Überwachte Skript-Ordner** blieben bis zu 5 min falsch, wenn eine Datei kurz gesperrt oder der Ordner neu angelegt war. Unlesbares wird weiter alle 10 s gelesen, alles jede Minute.
- **M: Ein verknüpfter Tab** zeigte nach einem Schreiben die Zeilen zur alten Zeile seiner verborgenen Quelle. Quellen lesen sofort.
- **M: Scheiterte der Modell-Export,** scheiterten die Wartenden einzeln nacheinander. Sie bekommen denselben Fehler.
- **K:** Session nach 5 min in Ruhe geschlossen; Sichtbarkeit auch nach einem Neuladen im minimierten Fenster; kein doppeltes Lesen; der Sprungpfad nennt keine überholte Zahl; Cache nach dem Warten immer geprüft.

Durchgang 2 am Stand `3220bcd3`: 0 S, 0 M, 5 K, alles behoben.
- **K:** Ein alter Exportfehler gilt nicht mehr für einen späteren Versuch; eine pausierte Serverlast bleibt nach dem Schließen in Ruhe stehen, bis der Nutzer sie anstößt; eine dauerhaft unlesbare Skriptdatei hebt den Minutentakt nur für einige Blicke auf; zwei Tests nachgezogen; ADR 0046 und `ui-state.md`.

## Bekannte Grenzen
- **LB1:** Die Struktur nach DDL lesen verborgene Tabs weiter sofort (LB4).
- **LB2:** Verborgene Verbindungen lesen nach einem Build ihre Spalten weiter sofort.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **LB6:** Überwachte Skript-Ordner werden jede Minute ganz gelesen. Alternative: seltener, dann fällt ein umbenannter und neu angelegter Ordner entsprechend später auf.
- **LB5:** 5 min bis zum Schließen der Session. Alternative: sofort.
- **LB7:** 2 s, nach 1 min 5 s, nach 10 min 30 s. Alternative: andere Stufen.
- **LB3, danach gebaut:** Der Struktur-Snapshot für „Seit deinem letzten Besuch“ wird nicht neu gelesen, wenn die Verbindung weniger als 1 Stunde weg war (`SinceLastVisitService.FreshFor`), je Verbindung im Speicher und nur für dieselbe Datenbank und denselben Login. Die Schema-Prüfung läuft weiter bei jedem Verbinden. Alternativen: bis zum nächsten Tag, oder wie bisher immer neu. Wie viele Prüfungen zugleich laufen, bleibt im Backlog.
- **Messen (LM4 bis LM7):** eine Zeile je Stunde im Log aus dem echten Alltag, als eigener kleiner PR. Alternative: ein Skript, das einen Arbeitstag durchspielt.

## Nachtrag: Code-Review von LB3 (2026-12-27)

Ein eigener Reviewer hat nur LB3 gelesen; der Nutzer wollte alle Befunde behoben und die Stunde **ab dem Abriss**.

- **Die Stunde zählte ab dem Lesen:** Riss das VPN zwei Stunden nach dem Verbinden ab, las wieder alles neu. Behoben: Sie zählt ab der letzten Antwort der Datenbank (`ActiveConnection.Life`, gesetzt vom Keep-alive), nicht ab dem Bemerken – nach einer Nacht im Ruhezustand fällt der Abriss erst morgens auf, und der Stand von gestern hätte als frisch gegolten.
- **„Höchstens eine Stunde später“ war falsch:** Geprüft wird nur beim Verbinden. Änderungen anderer erscheinen erst beim ersten Verbinden nach einer längeren Pause; Texte berichtigt.
- **ADR 0059 und der Hinweis in den Einstellungen** sagten noch „bei jedem Verbinden“: nachgezogen.
- **Adresse geändert, während die alte Verbindung offen ist:** Gelesen wird mit dem gespeicherten Profil, verglichen und gemerkt wurde das als Stand der offenen Datenbank. Behoben: dann weder vergleichen noch merken.
- **Grenze:** Ohne Keep-alive (Einstellung) zählt die Stunde ab dem Verbinden. Antwortet eine Verbindung ohne Pause über Tage, gilt nach einem kurzen Abriss der Stand vom ersten Tag.
- **Zweiter Durchgang:** Nach einer Nacht im Ruhezustand kann eine neu geöffnete Session antworten, bevor der Verlust der alten auffällt; der Stand von gestern galt damit wieder. Behoben: Nach einer Stille von einer Stunde zählt keine Antwort mehr (`ConnectLife.LongestGap`). Dazu ein ungenauer Satz in `docs/features.md`.
