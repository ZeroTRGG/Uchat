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
    public DbSet<MessageOperation> MessageOperations => Set<MessageOperation>();
    public DbSet<CallRecord> calls { get; set; } = null!;
    public DbSet<MlsKeyPackage> MlsKeyPackages => Set<MlsKeyPackage>();
    public DbSet<MlsDevice> MlsDevices => Set<MlsDevice>();
    public DbSet<MlsGroupRecord> MlsGroups => Set<MlsGroupRecord>();
    public DbSet<MlsGroupUpdate> MlsGroupUpdates => Set<MlsGroupUpdate>();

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
        modelBuilder.Entity<MlsDevice>(device =>
        {
            device.HasKey(x => new
            {
                x.UserId,
                x.DeviceId
            });

            device.HasOne<user>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

            device.HasIndex(x => x.IdentityPublicKey).IsUnique();
        });
        modelBuilder.Entity<MlsKeyPackage>(package =>
        {
            package.HasOne<user>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

            package.HasOne<user>().WithMany().HasForeignKey(x => x.ClaimedByUserId).OnDelete(DeleteBehavior.Restrict);

            package.HasIndex(x => x.Reference).IsUnique();

            package.HasIndex(x => new
            {
                x.UserId,
                x.DeviceId,
                x.ExpiresAt
            }).HasFilter("ClaimedAt IS NULL");

            package.HasIndex(x => new
            {
                x.ClaimedByUserId,
                x.ClaimedByDeviceId,
                x.ClaimRequestId
            }).IsUnique().HasFilter("ClaimRequestId IS NOT NULL");

            package.ToTable(table =>
            {
                table.HasCheckConstraint("CK_MlsKeyPackage_IdentitySignature", "IdentitySignature IS NULL OR length(IdentitySignature) = 64");
            });
        });
        modelBuilder.Entity<MlsGroupRecord>(group =>
        {
            group.HasKey(x => x.ChatId);

            group.Property(x => x.ChatId).ValueGeneratedNever();

            group.HasOne<Chat>().WithOne().HasForeignKey<MlsGroupRecord>(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);

            group.HasIndex(x => x.OperationId).IsUnique();
        });
        modelBuilder.Entity<MlsGroupUpdate>(update =>
        {
            update.HasKey(x => new
            {
                x.ChatId,
                x.Epoch
            });

            update.HasIndex(x => x.OperationId).IsUnique();

            update.HasOne<MlsGroupRecord>().WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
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
        modelBuilder.Entity<Message>(message =>
        {
            message.HasIndex(x => new
            {
                x.SenderId,
                x.SenderDeviceId,
                x.ClientMessageId
            }).IsUnique().HasFilter("SenderDeviceId IS NOT NULL AND ClientMessageId IS NOT NULL");

            message.Property(x => x.Version).IsConcurrencyToken();
        });
        modelBuilder.Entity<MessageOperation>(operation =>
        {
            operation.HasKey(x => new
            {
                x.UserId,
                x.DeviceId,
                x.OperationId
            });

            operation.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}