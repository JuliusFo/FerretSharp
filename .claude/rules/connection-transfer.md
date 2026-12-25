---
paths:
  - "src/FerretSharp.Core/Connections/Transfer/**"
  - "src/FerretSharp.UI/Components/Connections/ConnectionImportDialog*"
  - "src/FerretSharp.UI/Components/Connections/ConnectionExportDialog*"
  - "src/FerretSharp.UI/State/Connections/ConnectionTransfer*"
---

# Verbindungen importieren und exportieren (WP-35, ADR 0025)

- Fremde Dateien nur über `ImportJson` lesen (fehlende oder anders getypte Werte sind null) und über `ImportLimits` (16 MB, 10.000 Zip-Einträge) – nie `JsonSerializer.Deserialize` auf fremde Formate. `JsonElement.GetString`, `JsonProperty.Name` und `TryGetInt32` werfen `InvalidOperationException` (kein UTF-8, einzelnes Surrogat, falscher Typ): nur über `ImportJson.Text`/`Name` und `JsonFiles.VersionOf` (R23; Vorschlag, nicht bestätigt).
- Was der Import speichert, entsteht erst im Schreibvorgang aus der aktuellen Liste (`ConnectionManager.SaveManyAsync(Func…)`, `ConnectionImportPlan.Renewed`), nie aus dem Stand der Vorschau – sonst kommt eine inzwischen entzogene Freigabe zurück. Ein neues Feld in `ConnectionProfile`, das er übernimmt, steht in der Vorschau und in `ImportLimits.TooLong` (R23; Vorschlag, nicht bestätigt).
- Unsichtbar ist, was `VisibleText.IsHidden` sagt, nie eine eigene Liste oder eine Unicode-Kategorie: Manche Füllzeichen sind Buchstaben (U+3164) und passieren auch `\p{L}` und `char.IsLetterOrDigit`. Woran etwas unterschieden wird (User, Adresse, Umgebung), prüft oder säubert man ohne `emoji: true` (Code-Review R23, 3; Vorschlag, nicht bestätigt).
- Eine fremde URL zeigt `JdbcUrl.ForDisplay`: nur, was sich als Adresse liest. Nicht wieder herausschneiden, was nach Zugangsdaten aussieht – das ließ zweimal eine Form übrig (Code-Review R23, 8).
- Auch innerhalb von 16 MB: Jede Liste aus der Datei, die die Vorschau je Zeile zeigt oder gegen eine andere abgleicht, bekommt eine eigene Grenze, abgeglichen per `HashSet` bzw. `Dictionary` (eine Datei mit einer Million Umgebungen hing in O(n²), Review WP-103; 20.000 Verbindungen 14 s, Review 3.83.0, A14: `ImportLimits.MaxConnections`, 2.000, vom Nutzer bestätigt 2026-12-23).
- DBeavers `credentials-config.json`: nur `DbeaverCredentials.ReadUsers` (liest per `Utf8JsonReader` nur `user`, überschreibt den Puffer). Bei der Entwicklung **nie eine echte Credential-Datei des Nutzers entschlüsseln** (auch nicht, um Feldnamen zu sehen); Testdaten verschlüsselt der Test selbst (`EncryptForTests`).
- SQL Developer: `password` in `info` nie lesen; `NoPasswordConnection` ist auch mit gespeichertem Passwort `"TRUE"`.
- Lokale Pfade (C#-Projekt, Skriptordner, `TnsAdminPath`, Audit-Vorlage `AuditTemplatePath` seit WP-51, gewählte Solution `CodeSolution` seit WP-40, Modelldatei `ClrModelFile` seit WP-64 – alle aus `ConnectionProfile.LocalPaths`, ein neuer Pfad gehört dorthin und in `WithoutLocalPaths`) übernimmt der Import nur mit der Checkbox „Lokale Pfade übernehmen“ (Standard aus) und prüft sie auch erst dann (R23; Vorschlag, nicht bestätigt), der Export nur auf Wunsch; eine überschriebene Prod-Verbindung bleibt Prod, außer in der Vorschau anders gewählt (Entscheidungen des Nutzers, R5a, A4/A5). Eine überschriebene TNS-Verbindung behält ihren `TnsAdminPath`, auch „keinen“ (= Umgebung; Review 3.44.0, A30).
- Duplikate (gleiche Adresse und User) über `OracleAddress.SameAs` – dieselbe Regel wie die Zuordnung einer App zur Verbindung (WP-33): Host/Service/SID/Alias ohne Groß-/Kleinschreibung, leer = keiner, Port genau, `TnsAdminPath` zählt nicht. Ein JDBC-URL hat seinen eigenen Parser (`JdbcUrl`, `host:port:SID`), Descriptoren liest er nicht (Backlog).
- Testen ohne echte Daten: `--import-appdata=<scratch>` (`docs/e2e-testing.md`).
