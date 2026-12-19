using server.Datainfo;
using Microsoft.EntityFrameworkCore;


public class ApplicationDbContext : DbContext
{
    public DbSet<MessageReaction> MessageReactions { get; set; } = null!;
    public DbSet<user> users { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Chat> chats { get; set; } = null!;
    public DbSet<ChatMember> ChatMembers { get; set; } = null!;
    public DbSet<Message> messages { get; set; } = null!;
    public DbSet<CallRecord> calls { get; set; } = null!;

    public DbSet<Attachment> attachments { get; set; } = null!;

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
        modelBuilder.Entity<MessageReaction>(reaction =>
        {
            reaction.HasKey(r => new { r.MessageId, r.UserId, r.Emoji });
            reaction.HasOne(r => r.Message)
                .WithMany(m => m.Reactions)
                .HasForeignKey(r => r.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
            reaction.HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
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
        modelBuilder.Entity<ChatMember>()
            .HasKey(m => new { m.ChatId, m.UserId });
        modelBuilder.Entity<Message>()
            .HasOne(m => m.Sender)
            .WithMany()
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Message>()
            .HasIndex(m => new { m.ChatId, m.Id });
        modelBuilder.Entity<Message>()
            .HasIndex(m => m.Version)
            .IsUnique();
        modelBuilder.Entity<CallRecord>(call =>
        {
            call.HasOne(c => c.Caller).WithMany().HasForeignKey(c => c.CallerId).OnDelete(DeleteBehavior.Restrict);
            call.HasOne(c => c.Callee).WithMany().HasForeignKey(c => c.CalleeId).OnDelete(DeleteBehavior.Restrict);
            call.HasIndex(c => new { c.CallerId, c.StartedAt });
            call.HasIndex(c => new { c.CalleeId, c.StartedAt });
        });
        
    }
}