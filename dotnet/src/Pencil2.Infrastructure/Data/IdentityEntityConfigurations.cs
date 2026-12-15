// M0: users / user_cycle_access / settings / school_identity / page_role_access /
// login_attempts mappings (Electron schema.js column names preserved).
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

public sealed class UserAccountConfiguration : IEntityTypeConfiguration<UserAccount>
{
    /// <summary>Database-level guarantee that only the four stored roles can be saved.</summary>
    public const string RoleCheckName = "CK_users_role";

    public void Configure(EntityTypeBuilder<UserAccount> builder)
    {
        builder.ToTable("users", table =>
        {
            table.HasCheckConstraint(
                UserAccountConfiguration.RoleCheckName,
                "role IN ('directeur', 'censeur', 'surveillant', 'specialiste')");
            table.HasCheckConstraint(
                "CK_users_director_account_id",
                "director_account_id IS NULL OR director_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "CK_users_personally_managed_director",
                "NOT is_personally_managed_director OR (role = 'directeur' AND director_account_id IS NOT NULL)");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.Name).HasColumnName("name").IsRequired().UseCollation("NOCASE");
        builder.Property(e => e.FullName).HasColumnName("full_name").IsRequired();
        builder.Property(e => e.Email).HasColumnName("email");
        builder.Property(e => e.Role).HasColumnName("role").IsRequired();
        builder.Property(e => e.PasswordHash).HasColumnName("password_hash").IsAuditRedacted();
        builder.Property(e => e.Disabled).HasColumnName("disabled");
        builder.Property(e => e.MustChangePassword).HasColumnName("must_change_password");
        builder.Property(e => e.TemporaryPasswordExpiresAtUtc).HasColumnName("temporary_password_expires_at_utc");
        builder.Property(e => e.LastLoginAt).HasColumnName("last_login_at");
        builder.Property(e => e.DirectorAccountId).HasColumnName("director_account_id");
        builder.Property(e => e.IsPersonallyManagedDirector).HasColumnName("is_personally_managed_director");
        builder.Property(e => e.Revision).HasColumnName("revision");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(e => e.Email).IsUnique();
        builder.HasIndex(e => e.Name).IsUnique();
        builder.HasIndex(e => e.DirectorAccountId)
            .HasDatabaseName("ix_users_director_account_id")
            .HasFilter("director_account_id IS NOT NULL");
    }
}

public sealed class UserCycleAccessConfiguration : IEntityTypeConfiguration<UserCycleAccessRow>
{
    public void Configure(EntityTypeBuilder<UserCycleAccessRow> builder)
    {
        builder.ToTable("user_cycle_access");
        builder.HasKey(e => new { e.UserId, e.CycleCode });
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SettingRowConfiguration : IEntityTypeConfiguration<SettingRow>
{
    public void Configure(EntityTypeBuilder<SettingRow> builder)
    {
        builder.ToTable("settings");
        builder.HasKey(e => e.Key);
        builder.Property(e => e.Key).HasColumnName("key");
        builder.Property(e => e.Value).HasColumnName("value");
    }
}

public sealed class SchoolIdentityRowConfiguration : IEntityTypeConfiguration<SchoolIdentityRow>
{
    public void Configure(EntityTypeBuilder<SchoolIdentityRow> builder)
    {
        builder.ToTable("school_identity");
        builder.HasKey(e => e.Key);
        builder.Property(e => e.Key).HasColumnName("key");
        builder.Property(e => e.Value).HasColumnName("value").IsRequired();
    }
}

public sealed class PageRoleAccessConfiguration : IEntityTypeConfiguration<PageRoleAccessRow>
{
    public void Configure(EntityTypeBuilder<PageRoleAccessRow> builder)
    {
        builder.ToTable("page_role_access");
        builder.HasKey(e => new { e.PageKey, e.Role });
        builder.Property(e => e.PageKey).HasColumnName("page_key");
        builder.Property(e => e.Role).HasColumnName("role");
        builder.Property(e => e.Allowed).HasColumnName("allowed");
    }
}

public sealed class LoginAttemptConfiguration : IEntityTypeConfiguration<LoginAttemptRow>
{
    public void Configure(EntityTypeBuilder<LoginAttemptRow> builder)
    {
        builder.ToTable("login_attempts");
        builder.HasKey(e => e.UserId);
        builder.Property(e => e.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(e => e.Attempts).HasColumnName("attempts");
        builder.Property(e => e.LockedUntilMs).HasColumnName("locked_until_ms");
        builder.Property(e => e.UpdatedAtMs).HasColumnName("updated_at_ms");
        builder.HasOne<UserAccount>().WithMany()
            .HasForeignKey(e => e.UserId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
