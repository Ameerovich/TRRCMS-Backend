using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Infrastructure.Persistence.Configurations;

public class HouseholdFormerMemberConfiguration : IEntityTypeConfiguration<HouseholdFormerMember>
{
    public void Configure(EntityTypeBuilder<HouseholdFormerMember> builder)
    {
        builder.ToTable("HouseholdFormerMembers");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.RowVersion)
            .IsRowVersion();

        builder.HasIndex(m => new { m.HouseholdId, m.PersonId })
            .IsUnique()
            .HasDatabaseName("IX_HouseholdFormerMembers_HouseholdId_PersonId");

        builder.HasOne<Household>()
            .WithMany()
            .HasForeignKey(m => m.HouseholdId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Person>()
            .WithMany()
            .HasForeignKey(m => m.PersonId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
