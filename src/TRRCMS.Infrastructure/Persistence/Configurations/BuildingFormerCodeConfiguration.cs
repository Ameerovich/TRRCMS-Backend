using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Infrastructure.Persistence.Configurations;

public class BuildingFormerCodeConfiguration : IEntityTypeConfiguration<BuildingFormerCode>
{
    public void Configure(EntityTypeBuilder<BuildingFormerCode> builder)
    {
        builder.ToTable("BuildingFormerCodes");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Code)
            .IsRequired()
            .HasMaxLength(17)
            .HasComment("17-digit code the building had before it was renumbered");

        builder.Property(c => c.RowVersion)
            .IsRowVersion();

        builder.HasIndex(c => c.Code)
            .HasDatabaseName("IX_BuildingFormerCodes_Code");

        builder.HasOne<Building>()
            .WithMany()
            .HasForeignKey(c => c.BuildingId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
