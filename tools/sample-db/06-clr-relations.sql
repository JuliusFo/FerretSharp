-- A relationship only the C# sample model knows (WP-12): AUFTRAG.BEARBEITER_ID → MITARBEITER without a FK constraint,
-- as in projects that maintain their schema by hand. FerretSharp offers it in the FK navigation, marked "aus C#-Modell".
-- A second run fills the column only if one stopped before its comment, which comes last (see 05-clr-model.sql).
SET FEEDBACK OFF
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK

-- 03-vertrag.sql may have filled MITARBEITER already: add only the IDs the orders refer to.
INSERT INTO MITARBEITER (ID, BEZEICHNUNG)
SELECT n, 'Mitarbeiter ' || n FROM (SELECT LEVEL AS n FROM DUAL CONNECT BY LEVEL <= 25) WHERE n NOT IN (SELECT ID FROM MITARBEITER);
COMMIT;

DECLARE
  V_THERE  NUMBER;
  V_FILLED NUMBER;
BEGIN
  SELECT COUNT(*), COUNT(COMMENTS) INTO V_THERE, V_FILLED FROM USER_COL_COMMENTS WHERE TABLE_NAME = 'AUFTRAG' AND COLUMN_NAME = 'BEARBEITER_ID';
  IF V_THERE = 0 THEN
    EXECUTE IMMEDIATE 'ALTER TABLE AUFTRAG ADD (BEARBEITER_ID NUMBER(10))';
  END IF;
  IF V_FILLED = 0 THEN
    EXECUTE IMMEDIATE 'UPDATE AUFTRAG SET BEARBEITER_ID = CASE WHEN MOD(AUFTRAG_ID, 10) = 0 THEN NULL ELSE MOD(AUFTRAG_ID, 25) + 1 END';
    EXECUTE IMMEDIATE 'COMMENT ON COLUMN AUFTRAG.BEARBEITER_ID IS ''Bearbeiter (MITARBEITER.ID) – bewusst ohne FK-Constraint'''; -- commits the values
  END IF;
END;
/

EXIT
