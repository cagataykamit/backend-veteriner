using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Veteriner.Infrastructure.Persistence.Configurations;

public sealed class LabTestDefinitionConfiguration : IEntityTypeConfiguration<LabTestDefinition>
{
    public void Configure(EntityTypeBuilder<LabTestDefinition> b)
    {
        b.ToTable("LabTestDefinitions");

        b.HasKey(x => x.Id);

        b.Property(x => x.TenantId);
        b.Property(x => x.Code).HasMaxLength(LabTestDefinition.CodeMaxLength);
        b.Property(x => x.Name).IsRequired().HasMaxLength(LabTestDefinition.NameMaxLength);
        b.Property(x => x.Category).HasMaxLength(LabTestDefinition.CategoryMaxLength);
        b.Property(x => x.IsActive).IsRequired();
        b.Property(x => x.ServiceProductId);
        b.Property(x => x.CopiedFromId);
        b.Property(x => x.CreatedAtUtc).IsRequired();
        b.Property(x => x.UpdatedAtUtc);

        b.HasIndex(x => x.TenantId);
        // Sistem şablonunun kodu tekildir (seed eşlemesi).
        b.HasIndex(x => x.Code).IsUnique().HasFilter("[TenantId] IS NULL AND [Code] IS NOT NULL");
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ServiceProductId).OnDelete(DeleteBehavior.Restrict);

        b.OwnsMany(x => x.Parameters, p =>
        {
            p.ToTable("LabTestParameters");
            p.WithOwner().HasForeignKey("LabTestDefinitionId");
            p.Property<int>("Id").ValueGeneratedOnAdd();
            p.HasKey("Id");
            p.Property(x => x.Code).IsRequired().HasMaxLength(LabTestDefinition.CodeMaxLength);
            p.Property(x => x.Name).IsRequired().HasMaxLength(LabTestParameter.NameMaxLength);
            p.Property(x => x.Unit).HasMaxLength(LabTestParameter.UnitMaxLength);
            p.Property(x => x.ReferenceLow).HasPrecision(18, 4);
            p.Property(x => x.ReferenceHigh).HasPrecision(18, 4);
            p.Property(x => x.SortOrder).IsRequired();
        });
        b.Navigation(x => x.Parameters).HasField("_parameters").UsePropertyAccessMode(PropertyAccessMode.Field);

        b.OwnsMany(x => x.SpeciesRanges, r =>
        {
            r.ToTable("LabTestReferenceRanges");
            r.WithOwner().HasForeignKey("LabTestDefinitionId");
            r.Property<int>("Id").ValueGeneratedOnAdd();
            r.HasKey("Id");
            r.Property(x => x.ParameterCode).IsRequired().HasMaxLength(LabTestDefinition.CodeMaxLength);
            r.Property(x => x.SpeciesId).IsRequired();
            r.Property(x => x.Low).HasPrecision(18, 4);
            r.Property(x => x.High).HasPrecision(18, 4);
        });
        b.Navigation(x => x.SpeciesRanges).HasField("_speciesRanges").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
