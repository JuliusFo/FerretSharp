-- Columns for the C# sample model (samples/FerretSharp.SampleModel, WP-11): a J/N flag (custom bool converter) and a
-- customer kind stored as a number (enum without converter).
-- ALTER TABLE commits, so an error leaves the column behind without its values. Its comment comes last and says they are
-- in: a second run fills a column without one and leaves the others alone, whatever the user changed in them since.
SET FEEDBACK OFF
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK

DECLARE
  PROCEDURE ADD_COLUMN(P_NAME VARCHAR2, P_DEFINITION VARCHAR2, P_VALUE VARCHAR2, P_COMMENT VARCHAR2) IS
    V_THERE  NUMBER;
    V_FILLED NUMBER;
  BEGIN
    SELECT COUNT(*), COUNT(COMMENTS) INTO V_THERE, V_FILLED FROM USER_COL_COMMENTS WHERE TABLE_NAME = 'KUNDEN' AND COLUMN_NAME = P_NAME;
    IF V_THERE = 0 THEN
      EXECUTE IMMEDIATE 'ALTER TABLE KUNDEN ADD (' || P_NAME || ' ' || P_DEFINITION || ')';
    END IF;
    IF V_FILLED = 0 THEN
      EXECUTE IMMEDIATE 'UPDATE KUNDEN SET ' || P_NAME || ' = ' || P_VALUE;
      EXECUTE IMMEDIATE 'COMMENT ON COLUMN KUNDEN.' || P_NAME || ' IS ''' || P_COMMENT || ''''; -- commits the values
    END IF;
  END;
BEGIN
  ADD_COLUMN('GESPERRT', q'[CHAR(1 BYTE) DEFAULT 'N' NOT NULL CONSTRAINT CK_KUNDEN_GESPERRT CHECK (GESPERRT IN ('J', 'N'))]',
             q'[CASE WHEN MOD(KUNDE_ID, 37) = 0 THEN 'J' ELSE 'N' END]', 'J = gesperrt, N = nicht gesperrt');
  ADD_COLUMN('KUNDENART', 'NUMBER(2) DEFAULT 1 NOT NULL', 'MOD(KUNDE_ID, 3) + 1', '1 = Privat, 2 = Gewerbe, 3 = Behörde');
END;
/

EXIT
