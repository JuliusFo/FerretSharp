# Klein: Designer – getippte Spaltennamen wie in Oracle großgeschrieben

Branch `fix/designer-name-case` (von `main`), 2026-12-16.

## Anlass
Rückmeldung eines Kollegen, vom Nutzer weitergegeben: Er hat im Designer eine neue Spalte versehentlich klein getippt (`neue_spalte`), FerretSharp hat sie in Anführungszeichen genau so angelegt. Laut seiner Aussage legt HORA den Namen ohne Anführungszeichen an, Oracle macht ihn dann groß.

Bewertung: Für Oracle stimmt das – ungequotet ist ein Name groß, nur `"…"` hält die Schreibweise; der SQL Developer macht es im Tabellendialog genauso. Ob HORA es so macht, ist nicht geprüft. Im Designer lasen Tabellen-, Index- und Constraint-Namen getippte Namen schon so (`OracleIdentifier.Normalize`), nur Spaltennamen nicht: Sie gingen exakt in die DDL, eine Warnung „braucht Anführungszeichen“ stand nur im Chip des Kopfes.

Entscheidung des Nutzers („Ja, umsetzen“ auf den Vorschlag hin): getippte Namen wie Oracle lesen – ohne Anführungszeichen groß, in `"…"` exakt; vorhandene Namen bleiben.

## Gebaut
- Core `OracleIdentifier.AsTyped(name)`: ein Name aus dem Dictionary für ein Feld, das der Nutzer bearbeitet – so, dass `Normalize` ihn unverändert zurückgibt: `KUNDE` und `DATE` wie sie sind, `neue_spalte` als `"neue_spalte"`. Anders als `QuoteIfNeeded` (für SQL: quotet auch reservierte Wörter).
- UI `DesignColumn.DictionaryName` (= `Normalize(Name)`) statt `Name.Trim()` überall, wo der Designer den Spaltennamen weitergibt: `ToColumn`, `TableDesignerDraft.ColumnNames`, `Rebase`, `TakeOverReplacements`, `ToDraft`, in `TableDesigner.razor` Code-Verwendung (umbenannte Spalten) und Property-Zeilen.
- Vorhandene Spalten und Constraints zeigen ihren Namen über `AsTyped`: Eine Spalte `neue_spalte` steht als `"neue_spalte"` im Feld und gilt unberührt nicht als umbenannt. Tippt man sie ohne Anführungszeichen, ist es eine Umbenennung nach `NEUE_SPALTE` – so lässt sich die Spalte des Kollegen reparieren.
- **Nebenbei behoben:** Ein vorhandener Constraint mit Kleinbuchstaben im Namen galt sofort als umbenannt (`ExistingConstraint.IsRenamed` normalisierte nur den getippten Namen). `TakeOverReplacements` übernahm einen Check-Namen jetzt wie getippt statt schon normalisiert (ein gemischt geschriebener Name wäre beim nächsten `Normalize` groß geworden).
- Die Warnung „braucht Anführungszeichen“ bleibt für Namen in `"…"`, mit Leerzeichen und für reservierte Wörter.

## Tests
- `OracleIdentifierTests.AsTyped_quotes_what_typing_plain_would_change` (auch: `Normalize(AsTyped(x)) == x`).
- `TableDesignerDraftTests.A_new_column_s_name_is_read_as_oracle_reads_it` (klein, mit Leerraum, in Anführungszeichen samt Warnung), `An_existing_lower_case_name_shows_in_quotes_and_stays` (Spalte und Check unverändert, Umbenennung nach Großbuchstaben).

## Offen (Fragen an den Nutzer)
- Das Feld zeigt weiter, was getippt wurde (`neue_spalte`), erst Skript und C#-Zeilen zeigen `NEUE_SPALTE` – wie bei Constraint- und Indexnamen. Soll das Feld beim Verlassen auf die Großschreibung springen?
