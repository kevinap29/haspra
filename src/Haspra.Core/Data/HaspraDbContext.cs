using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Data;

public sealed class HaspraDbContext(DbContextOptions<HaspraDbContext> options) : DbContext(options)
{
    public DbSet<WorkspaceEntity> Workspaces => Set<WorkspaceEntity>();
    public DbSet<AuditEntryEntity> AuditEntries => Set<AuditEntryEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkspaceEntity>(entity =>
        {
            entity.ToTable("workspaces");
            entity.HasKey(e => e.Alias);
            entity.Property(e => e.Alias).HasColumnName("alias").IsRequired();
            entity.Property(e => e.RootPath).HasColumnName("root_path").IsRequired();
            entity.Property(e => e.Enabled).HasColumnName("enabled").HasConversion<int>().IsRequired();
            entity.Property(e => e.Policy).HasColumnName("policy").IsRequired();
            entity.Property(e => e.AutoApproveOverride).HasColumnName("auto_approve_override").IsRequired();
            entity.Property(e => e.ProtectedBranchesJson).HasColumnName("protected_branches_json").IsRequired();
            entity.Property(e => e.CreatedUtc).HasColumnName("created_utc").IsRequired();
            entity.Property(e => e.UpdatedUtc).HasColumnName("updated_utc").IsRequired();
        });

        modelBuilder.Entity<AuditEntryEntity>(entity =>
        {
            entity.ToTable("audit_entries");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").IsRequired();
            entity.Property(e => e.TimestampUtc).HasColumnName("timestamp_utc").IsRequired();
            entity.Property(e => e.RequestId).HasColumnName("request_id").IsRequired();
            entity.Property(e => e.Tool).HasColumnName("tool").IsRequired();
            entity.Property(e => e.Workspace).HasColumnName("workspace").IsRequired();
            entity.Property(e => e.Decision).HasColumnName("decision").IsRequired();
            entity.Property(e => e.Gate).HasColumnName("gate").IsRequired();
            entity.Property(e => e.ErrorCode).HasColumnName("error_code");
            entity.Property(e => e.DurationMs).HasColumnName("duration_ms").IsRequired();
            entity.Property(e => e.Summary).HasColumnName("summary").IsRequired();
            entity.Property(e => e.DetailsJson).HasColumnName("details_json").IsRequired();
            entity.Property(e => e.RawBytes).HasColumnName("raw_bytes").IsRequired();
            entity.Property(e => e.ReturnedBytes).HasColumnName("returned_bytes").IsRequired();
        });
    }
}
