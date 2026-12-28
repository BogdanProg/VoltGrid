using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace VoltGrid.Infrastructure.Persistence.Configurations;

public class StoredSessionSnapshotConfiguration : IEntityTypeConfiguration<StoredSessionSnapshot>
{
    public void Configure(EntityTypeBuilder<StoredSessionSnapshot> builder)
    {
        builder.HasKey(s => new { s.SessionId, s.Version });
        builder.Property(s => s.State)
            .HasColumnType("jsonb");
    }
}