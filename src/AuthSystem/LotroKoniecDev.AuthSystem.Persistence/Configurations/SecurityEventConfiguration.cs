using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.AuthSystem.Persistence.Configurations;

internal sealed class SecurityEventConfiguration : IEntityTypeConfiguration<SecurityEvent>
{
    private const int EnumMaxLength = 64;

    public void Configure(EntityTypeBuilder<SecurityEvent> builder)
    {
        builder.ToTable("SecurityEvents");

        builder.HasKey(securityEvent => securityEvent.Id);

        // Every property is get-only, so EF Core maps it only through its own Property() call.
        builder.Property(securityEvent => securityEvent.Id)
            .ValueGeneratedNever();

        builder.Property(securityEvent => securityEvent.OccurredAt);

        builder.Property(securityEvent => securityEvent.SubjectUserId);

        builder.Property(securityEvent => securityEvent.Kind)
            .HasConversion<string>()
            .HasMaxLength(EnumMaxLength);

        builder.Property(securityEvent => securityEvent.Actor)
            .HasConversion<string>()
            .HasMaxLength(EnumMaxLength);

        builder.Property(securityEvent => securityEvent.IpAddress);

        builder.Property(securityEvent => securityEvent.UserAgent)
            .HasMaxLength(SecurityEvent.UserAgentMaxLength);

        builder.Property(securityEvent => securityEvent.MaskedEmail)
            .HasMaxLength(SecurityEvent.MaskedEmailMaxLength);

        builder.Property(securityEvent => securityEvent.MaskedNewEmail)
            .HasMaxLength(SecurityEvent.MaskedEmailMaxLength);

        builder.Property(securityEvent => securityEvent.Reason)
            .HasConversion<string>()
            .HasMaxLength(EnumMaxLength);

        // The admin's view reads one account's events newest first, a page at a time (spec 0015).
        builder.HasIndex(securityEvent => new
            {
                securityEvent.SubjectUserId,
                securityEvent.OccurredAt,
                securityEvent.Id
            });
    }
}
