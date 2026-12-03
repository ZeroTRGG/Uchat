using AeroChat.Datainfo;
using Microsoft.EntityFrameworkCore;


public class ApplicationDbContext : DbContext
{
    public DbSet<user> users { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
    if (!optionsBuilder.IsConfigured)
      {
        optionsBuilder.UseSqlite("Data Source=uchat.db");
      }
    }

    //конструктор 
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
        
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) {
    modelBuilder.Entity<user>()
      .HasIndex(x => x.Email)
      .IsUnique();

        modelBuilder.Entity<user>()
      .HasIndex(x => x.Username)
      .IsUnique();
  }
    
}