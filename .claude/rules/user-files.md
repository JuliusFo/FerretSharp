---
paths:
  - "src/FerretSharp.Core/IO/**"
  - "src/FerretSharp.Core/Scripts/**"
  - "src/FerretSharp.Core/Display/**"
  - "src/FerretSharp.Core/ClrModel/Report/**"
  - "src/FerretSharp.Core/ClrModel/Host/ModelFile*"
  - "tests/FerretSharp.Core.Tests/Scripts/**"
---

# Dateien in Ordnern des Nutzers (geteilte Repositories)

SQL-Skripte (WP-77, Format und Kopf: `docs/sql-scripts.md`), Anzeigespalten, Ausnahmen des Berichts, Audit-Vorlagen und exportierte Modelldateien liegen oft im Repository der Firma: Inhalt, Namen und Links darin kommen von anderen.

- Schreiben über `AtomicFile.WriteInUserFolderAsync` bzw. `AtomicJsonFile.WriteInUserFolderAsync` (eigener Temp-Name, `CreateNew`), nie `WriteAsync` mit festem `x.tmp`: Ein Link dieses Namens leitete den Inhalt in eine Datei außerhalb, `x` wurde selbst zum Link, eine eigene `x.tmp` des Nutzers wurde ersetzt (Review WP-77). `WriteAsync` nur im eigenen Datenordner.
- `File.Exists` sagt bei jedem Fehler „nein“, auch bei einer Freigabe, die nicht antwortet: „fehlt“ nur aus `FileNotFoundException`/`DirectoryNotFoundException` beim Öffnen ableiten. Wer „fehlt“ gelesen hat und später schreibt, legt nur an (`AtomicJsonFile.Create…Async`, im Datenordner `JsonFileWriter` bzw. `StateFile`), sonst ersetzt der leere Stand die wieder erreichbare Datei (Review 3.84.0 saved-state, GS1).
- Eigene Dateien nur über `AtomicJsonFile`/`VersionedJsonFile`: Sie laufen im Pool. Ein Speicher nimmt als Sperre `FileGate`, keinen eigenen `SemaphoreSlim`: Es hält die Reihenfolge der Aufrufe, braucht den UI-Thread nicht (den das Beenden blockiert) und zählt für `WhenWrittenAsync` (GS4). In der Sperre nie auf ein anderes Programm warten – sie gilt für alle Verbindungen. Eine Komponente wartet in `OnInitializedAsync` nicht darauf, wenn sie in `OnParametersSet` etwas setzt: Blazor ruft es erst danach auf (Schnellsuche, R28).
- „Strikt unter der Wurzel“ nicht mit `TrimEndingDirectorySeparator(root) + Trenner` prüfen: Ein Laufwerk (`S:\`) behält seinen Trenner, jeder Pfad darunter galt als „außerhalb“ (Review WP-77, `ScriptPaths.Below`). Links unter der Wurzel über `FileSystemInfo.LinkTarget` erkennen, nicht über `ReparsePoint` – OneDrive-Platzhalter sind auch Reparse Points.
- Ordner im Hintergrund lesen: je Ordner „läuft schon / noch einmal“ statt einer Sperre für alle, und nach dem `await` mit `ConfigureAwait(false)` weiter – eine Freigabe hinter stillem VPN staute sonst alle 10 s einen Lauf auf, hielt die anderen Ordner auf und ließ `Directory.Exists` im UI-Thread laufen (Review WP-77). Eine fehlende geteilte Wurzel nicht still neu anlegen.
- Werte aus Workspace- und Einstellungsdateien, die von Hand geändert sein können, beim Laden prüfen (null in Listen, Pfad nur aus Anführungszeichen) und nie ungeprüft in eine geteilte Datei schreiben (Review WP-77).
- Eine eigene JSON-Datei teilweise retten (`SettingsStore.WithoutUnreadable`): `JsonNode` wirft bei doppelten Schlüsseln erst beim ersten Zugriff auf das Objekt `ArgumentException`, nicht beim `Parse`; und ein Converter, der selbst deserialisiert (`SettingsMap`), meldet Fehlerpfade relativ zu sich (`$.x`, ohne die Einstellung) – den ganzen Rumpf fangen, Map-Einträge vorher einzeln prüfen (Review fix-robustness).
- Text aus Dateien in Ordnern des Nutzers ist fremde Eingabe ohne Vertrauen in seine Form: Was ihn vervielfacht oder umbaut (Listen-Binds aufklappen), bekommt eine Größengrenze (auch ein Vergleich wie die Tippfehler-Distanz: erst nach Länge filtern, dann kopieren oder rechnen – Review WP-89, 5/N4), baut einmal (kein Ersetzen Stück für Stück über den ganzen Text, kein `+=` je Zeile, Abgleich per `HashSet` statt `Any`; R23; Vorschlag, nicht bestätigt) und läuft nicht im UI-Thread; Namen, die gegen belegte gesucht werden, über einen fortlaufenden Zähler – nie über einen Stamm, der zurückspringen kann (Review WP-84: Endlosschleife, Text in Gigabyte-Größe).
- Was FerretSharp in eine geteilte Datei schreibt, liest es beim nächsten Mal mit den Regeln des Lesens, nicht des Schreibens: jede Kopfzeile per Rundreise testen (`Parse(Compose(…))`). Eine beim Speichern als Fehler gemeldete `@param`-Zeile war in der Datei ein gültiger Parameter, nach dem das Zellmenü fragte (Review fix-script-header-in-editor, N1).
- Werte für die Parameter eines Skripts setzt nur `ScriptRun.Prepare` zusammen (Namensabgleich, NULL, Listen; Zellmenü und Agent, R12 A11); was der Agent darf: `mcp.md`.
- `CachedFileRead` wartet im UI-Thread nur 100 ms und gibt sonst den letzten Stand zurück: Wer die Datei selbst geschrieben hat oder das Ergebnis festhält (Rollout, „Seit deinem letzten Besuch“), liest im Pool (`Task.Run`); wer beim Rendern fragt, abonniert `Changed` (Code-Review R19).
