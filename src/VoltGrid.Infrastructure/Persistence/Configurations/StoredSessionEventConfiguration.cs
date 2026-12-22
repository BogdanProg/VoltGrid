using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace VoltGrid.Infrastructure.Persistence.Configurations;

public class StoredSessionEventConfiguration : IEntityTypeConfiguration<StoredSessionEvent>
{
    public void Configure(EntityTypeBuilder<StoredSessionEvent> builder)
    {
        builder.HasKey(e => new { e.SessionId, e.Version });
        builder.Property(e => e.EventType)
            .HasMaxLength(100);
        builder.Property(e => e.Payload)
            .HasColumnType("jsonb");
    }
}