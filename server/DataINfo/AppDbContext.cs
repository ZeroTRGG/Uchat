using server.Datainfo;
using Microsoft.EntityFrameworkCore;


public class ApplicationDbContext : DbContext
{
    public DbSet<user> users { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var dbPath = Path.Combine(AppContext.BaseDirectory, "uchat.db");
            var connectionString = $"Data Source={dbPath}";

            optionsBuilder.UseSqlite(connectionString);//потом поменять расположение
        }
    }

    //конструктор 
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {

    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<user>()
            .HasIndex(x => x.Email)
            .IsUnique();

        modelBuilder.Entity<user>()
            .HasIndex(x => x.Username)
            .IsUnique();

        modelBuilder.Entity<RefreshToken>(token =>
        {
            token.HasOne<user>()
                .WithMany()
                .HasForeignKey(x => x.UserId);

            token.HasIndex(x => new { x.UserId, x.DeviceId });

            token.HasIndex(x => x.TokenHash).IsUnique();

            token.HasIndex(x => x.FamilyId)
                .IsUnique()
                .HasFilter("RotatedAt IS NULL AND RevokedAt IS NULL");
        });
    }

}