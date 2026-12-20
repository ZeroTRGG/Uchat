namespace server.Datainfo;

public class Chat
{
    public int Id { get; set; }

    public string? Title { get; set; }

    public List<ChatMember> Members { get; set; } = [];
}

public class ChatMember
{
    public int ChatId { get; set; }
    public Chat Chat { get; set; } = null!;

    public int UserId { get; set; }
    public user User { get; set; } = null!;
}

public class Message
{
    public int Id { get; set; }

    public int ChatId { get; set; }
    public Chat Chat { get; set; } = null!;

    public int SenderId { get; set; }
    public user Sender { get; set; } = null!;

    public string Body { get; set; } = string.Empty;
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public bool IsDeleted { get; set; }

    public long Version { get; set; }

    public int? CallId { get; set; }

    public Guid? ClientMessageId { get; set; }
    public Guid? SenderDeviceId { get; set; }
}

public sealed class MessageOperation
{
    public int UserId { get; set; }

    public Guid DeviceId { get; set; }

    public Guid OperationId { get; set; }

    public int ChatId { get; set; }

    public int MessageId { get; set; }

    public Message Message { get; set; } = null!;

    public required byte[] RequestHash { get; set; }
}