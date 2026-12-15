# Klein: Standard-Audit-Vorlage – Spalten je Zeile, Kommentar von AUDIT_ID → Release 3.81.0

Branch `fix/audit-default-template-layout` (von `main`), 2026-12-15.

## Anlass
Zwei Rückmeldungen eines Kollegen zur eingebauten Audit-Vorlage (WP-26), vom Nutzer zur Bewertung weitergegeben:
- Der Kommentar „Running number of the audit row“ an `AUDIT_ID` ist schiefes Englisch: „running“ meint eher „in Bewegung“, fortlaufend sei „consecutive“ oder „serial“.
- Im erzeugten Trigger sollen die Spalten je in eine eigene Zeile, damit er übersichtlicher wird.

Bewertung und Entscheidung des Nutzers („Ja, beides umsetzen“ auf den Vorschlag hin):
- Neuer Kommentar „Sequence number of the audit row“. Nicht „consecutive“: Identity und Sequence haben Lücken (Cache, Rollback), das Wort verspräche Lückenlosigkeit. „Serial number“ liest sich als Seriennummer eines Geräts.
- Feste Einrückung der Spalten, weil `{audit_table}` je Tabelle anders lang ist und sich an der Klammer nicht ausrichten lässt.
- Das Firmenmuster des Nutzers in Doku und Tests („Running number (AUDIT_ID_SEQ)“) bleibt: Es bildet seine eigene Vorlage nach.

## Gebaut
- `DefaultAuditTemplate.sql`: Beide INSERTs des Triggers schreiben jede Basisspalte in eine eigene Zeile, in der Spaltenliste und in VALUES (`{each},⏎      {column}{end}`). Keine Codeänderung nötig: Der Text im `{each}` durfte schon Zeilenumbrüche enthalten.
- Kommentar von `AUDIT_ID` neu.
- Vorhandene Trigger bleiben, bis sie neu geschrieben werden: Der Abgleich vergleicht Trigger über ihre Spalten, nicht als Text.

## Nachtrag: Code-Review (2026-12-15)
Entscheidung des Nutzers zu Befund 1: „Alten Kommentar dulden“.
1. M – Der neue Kommentar machte jede Audit-Tabelle der Standardvorlage „veraltet · 1 Kommentar“ (Kommentare folgen der Vorlage), auf Prod bis zum Entsperren; jeder Designer-Plan einer auditierten Tabelle bekam einen Schritt `COMMENT ON COLUMN … AUDIT_ID`. **Behoben:** Die eingebaute Vorlage kennt frühere Kommentare ihrer eigenen Spalten (`AuditTemplate.FormerComments`, nur in `AuditTemplates.Default` gesetzt); `AuditPlanner.Draft` lässt einen solchen Kommentar stehen. Eine eigene Vorlage duldet ihn nicht. Test `AuditPlannerTests.The_built_in_template_s_former_comment_of_audit_id_stays` (Gegenprobe: ohne die Duldung scheitert der Fall der Standardvorlage).
2. K – Die Doku sagte, der Text im `{each}` beginne mit dem Zeilenumbruch; er beginnt mit Komma und Umbruch. **Behoben.**
3. K – Testlücken: Die Spaltenliste des I/U-INSERT war nicht festgehalten (wortgleich mit dem DELETE-Zweig), der Kommentartext nicht. **Behoben** in `AuditTemplateTests.Default_template_parses_and_renders`.
- Verworfen: „eigene Festlegungen als gesetzt in der Doku“ – Kommentartext und Einrückung hat der Nutzer freigegeben.

## Fallen
- Ein geänderter Kommentar einer eigenen Spalte der eingebauten Vorlage markiert jede damit angelegte Audit-Tabelle als veraltet. Den alten Text in `FormerComments` aufnehmen (Regel `ddl.md`).

## E2E
Nicht geprüft: Die Änderung ist Vorlagentext und Planer-Logik, beides in Unit-Tests; `AuditTests` (Integration) legt den Trigger der Standardvorlage gegen Oracle an.
