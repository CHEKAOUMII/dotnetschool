-- Installed after Transfers.sql. Keep routing generations separate from archive sequence numbers.
-- Only the lifecycle role can create archives or enter CutoffEffective.
ALTER TABLE director.transfer_operations ADD COLUMN IF NOT EXISTS revoked_access_generation bigint;
ALTER TABLE director.archives ADD COLUMN IF NOT EXISTS closed_access_generation bigint;
ALTER TABLE director.archives ADD COLUMN IF NOT EXISTS replacement_access_generation bigint;

CREATE OR REPLACE FUNCTION director.capture_cutoff_generation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $body$
BEGIN
    SELECT access_generation - 1 INTO STRICT NEW.revoked_access_generation
    FROM registry.tenants WHERE tenant_id = NEW.source_tenant_id AND access_generation > 1
      AND status IN ('Archiving','Suspended','Archived');
    RETURN NEW;
END
$body$;
REVOKE ALL ON FUNCTION director.capture_cutoff_generation() FROM PUBLIC;
DROP TRIGGER IF EXISTS capture_cutoff_generation ON director.transfer_operations;
CREATE TRIGGER capture_cutoff_generation BEFORE UPDATE OF status ON director.transfer_operations
FOR EACH ROW WHEN (NEW.status = 'CutoffEffective' AND OLD.status = 'Scheduled')
EXECUTE FUNCTION director.capture_cutoff_generation();

CREATE OR REPLACE FUNCTION director.capture_closed_generation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $body$
BEGIN
    SELECT access_generation INTO STRICT NEW.closed_access_generation
    FROM registry.tenants WHERE tenant_id = NEW.tenant_id AND status IN ('Archiving','Suspended','Archived');
    RETURN NEW;
END
$body$;
REVOKE ALL ON FUNCTION director.capture_closed_generation() FROM PUBLIC;
DROP TRIGGER IF EXISTS capture_closed_generation ON director.archives;
CREATE TRIGGER capture_closed_generation BEFORE INSERT ON director.archives
FOR EACH ROW WHEN (NEW.status = 'Archiving')
EXECUTE FUNCTION director.capture_closed_generation();
