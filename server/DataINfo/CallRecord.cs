namespace server.Datainfo;

public enum CallStatus
{
    Ringing,
    Ongoing,
    Completed,
    Missed
}

public class CallRecord
{
    public int Id { get; set; }

    public int ChatId { get; set; }
    public Chat Chat { get; set; } = null!;

    public int CallerId { get; set; }
    public user Caller { get; set; } = null!;

    public int CalleeId { get; set; }
    public user Callee { get; set; } = null!;

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    public CallStatus Status { get; set; }
}
