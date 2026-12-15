using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class _0008_SchoolIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The school database's fixed tenant identity lives outside the
            // application schema (public): the provisioner writes the single
            // row once, and the runtime school role may only read it (the
            // fixture grants USAGE on this schema plus SELECT on the table).
            // A tenant_id mismatch quarantines that one destination; the row
            // is never repaired by changing the identity, and the unique
            // constant-expression index makes a second row impossible.
            migrationBuilder.Sql("""
                CREATE SCHEMA IF NOT EXISTS school_identity;
                REVOKE ALL ON SCHEMA school_identity FROM PUBLIC;

                CREATE TABLE IF NOT EXISTS school_identity.identity (
                    tenant_id uuid NOT NULL,
                    CONSTRAINT pk_school_identity PRIMARY KEY (tenant_id)
                );

                CREATE UNIQUE INDEX IF NOT EXISTS ux_school_identity_singleton
                    ON school_identity.identity ((1));

                CREATE OR REPLACE FUNCTION school_identity.identity_immutable_guard()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $guard$
                BEGIN
                    RAISE EXCEPTION 'school_identity.identity is immutable once written'
                        USING ERRCODE = '42501';
                END
                $guard$;

                DROP TRIGGER IF EXISTS identity_no_update ON school_identity.identity;
                CREATE TRIGGER identity_no_update
                    BEFORE UPDATE ON school_identity.identity
                    FOR EACH ROW EXECUTE FUNCTION school_identity.identity_immutable_guard();

                DROP TRIGGER IF EXISTS identity_no_delete ON school_identity.identity;
                CREATE TRIGGER identity_no_delete
                    BEFORE DELETE ON school_identity.identity
                    FOR EACH ROW EXECUTE FUNCTION school_identity.identity_immutable_guard();

                DROP TRIGGER IF EXISTS identity_no_truncate ON school_identity.identity;
                CREATE TRIGGER identity_no_truncate
                    BEFORE TRUNCATE ON school_identity.identity
                    FOR EACH STATEMENT EXECUTE FUNCTION school_identity.identity_immutable_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS school_identity.identity;
                DROP FUNCTION IF EXISTS school_identity.identity_immutable_guard();
                DROP SCHEMA IF EXISTS school_identity;
                """);
        }
    }
}
