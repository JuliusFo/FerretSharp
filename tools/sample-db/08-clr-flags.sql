-- A flags enum for the C# sample model: KUNDEN.MERKMALE holds the sum of Kundenmerkmale (Stammkunde = 1,
-- Newsletter = 2, Lastschrift = 4, Export = 8). Every 101st customer has a bit no member stands for (16).
-- A second run fills the column only if one stopped before its comment, which comes last (see 05-clr-model.sql).
SET FEEDBACK OFF
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK

DECLARE
  V_THERE  NUMBER;
  V_FILLED NUMBER;
BEGIN
  SELECT COUNT(*), COUNT(COMMENTS) INTO V_THERE, V_FILLED FROM USER_COL_COMMENTS WHERE TABLE_NAME = 'KUNDEN' AND COLUMN_NAME = 'MERKMALE';
  IF V_THERE = 0 THEN
    EXECUTE IMMEDIATE 'ALTER TABLE KUNDEN ADD (MERKMALE NUMBER(3) DEFAULT 0 NOT NULL)';
  END IF;
  IF V_FILLED = 0 THEN
    EXECUTE IMMEDIATE 'UPDATE KUNDEN SET MERKMALE = MOD(KUNDE_ID, 16) + CASE WHEN MOD(KUNDE_ID, 101) = 0 THEN 16 ELSE 0 END';
    EXECUTE IMMEDIATE 'COMMENT ON COLUMN KUNDEN.MERKMALE IS ''Summe: 1 = Stammkunde, 2 = Newsletter, 4 = Lastschrift, 8 = Export'''; -- commits the values
  END IF;
END;
/

EXIT
