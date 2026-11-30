using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ServicoPalavra.Infrastructure.Persistence.DataProtectionMigrations;

[DbContext(typeof(DataProtectionDbContext))]
internal sealed class DataProtectionDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasAnnotation("ProductVersion", "10.0.15")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);
        modelBuilder.UseIdentityByDefaultColumns();

        modelBuilder.Entity("Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey", key =>
        {
            key.Property<int>("Id").ValueGeneratedOnAdd().HasColumnType("integer");
            key.Property<string>("FriendlyName").HasColumnType("text");
            key.Property<string>("Xml").HasColumnType("text");
            key.HasKey("Id");
            key.ToTable("DataProtectionKeys");
        });
    }
}
