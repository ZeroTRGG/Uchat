using Microsoft.EntityFrameworkCore;
using server.Datainfo;

namespace server.Chats;

public sealed class CallService(ApplicationDbContext db, ChatService chats)
{
    private const int MaxHistory = 100;
    private static readonly TimeSpan RingTimeout = TimeSpan.FromSeconds(60);

    public async Task<CallDto> StartAsync(int userId, int chatId)
    {
        var chat = await db.chats
            .Include(c => c.Members)
            .SingleOrDefaultAsync(c => c.Id == chatId && c.Members.Any(m => m.UserId == userId))
            ?? throw new ChatException("Chat not found.");
        if (chat.Title is not null || chat.Members.Count != 2)
            throw new ChatException("Calls are only available in direct chats.");

        var call = new CallRecord
        {
            ChatId = chatId,
            CallerId = userId,
            CalleeId = chat.Members.Single(m => m.UserId != userId).UserId,
            StartedAt = DateTimeOffset.UtcNow,
            Status = CallStatus.Ringing
        };
        db.calls.Add(call);
        await db.SaveChangesAsync();
        return await GetAsync(call.Id);
    }

    public async Task<CallDto?> GetIncomingAsync(int userId)
    {
        var since = DateTimeOffset.UtcNow - RingTimeout;
        var id = await db.calls
            .Where(c => c.CalleeId == userId && c.Status == CallStatus.Ringing && c.EndedAt == null)
            .OrderByDescending(c => c.Id)
            .Select(c => new { c.Id, c.StartedAt })
            .FirstOrDefaultAsync();
        return id is not null && id.StartedAt >= since ? await GetAsync(id.Id) : null;
    }

    public async Task<CallDto> AnswerAsync(int userId, int callId)
    {
        var call = await db.calls.SingleOrDefaultAsync(c => c.Id == callId && c.CalleeId == userId)
            ?? throw new ChatException("Call not found.");
        if (call.Status == CallStatus.Ringing)
        {
            call.Status = CallStatus.Ongoing;
            call.AnsweredAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        return await GetAsync(call.Id);
    }

    public async Task<(CallDto Call, MessageDto? Message)> EndAsync(int userId, int callId)
    {
        var call = await db.calls.SingleOrDefaultAsync(c => c.Id == callId && (c.CallerId == userId || c.CalleeId == userId))
            ?? throw new ChatException("Call not found.");
        if (call.EndedAt is not null)
            return (await GetAsync(call.Id), null);

        call.EndedAt = DateTimeOffset.UtcNow;
        call.Status = call.AnsweredAt is null ? CallStatus.Missed : CallStatus.Completed;
        await db.SaveChangesAsync();

        var message = await chats.AddCallMessageAsync(call.ChatId, call.CallerId, call.Id, CallText(call), call.EndedAt.Value);
        return (await GetAsync(call.Id), message);
    }

    private static string CallText(CallRecord call)
    {
        if (call is not { AnsweredAt: { } answered, EndedAt: { } ended })
            return "📞 Missed call";

        var duration = ended - answered;
        return $"📞 Call · {duration.ToString(duration >= TimeSpan.FromHours(1) ? @"h\:mm\:ss" : @"mm\:ss")}";
    }

    public async Task<List<CallDto>> GetHistoryAsync(int userId)
    {
        var ids = await db.calls
            .Where(c => c.CallerId == userId || c.CalleeId == userId)
            .OrderByDescending(c => c.Id)
            .Take(MaxHistory)
            .Select(c => c.Id)
            .ToListAsync();
        var calls = await Query().Where(c => ids.Contains(c.Id)).ToListAsync();
        return calls.OrderByDescending(c => c.Id).Select(ToDto).ToList();
    }

    private async Task<CallDto> GetAsync(int callId) =>
        ToDto(await Query().SingleAsync(c => c.Id == callId));

    private IQueryable<CallRecord> Query() =>
        db.calls.AsNoTracking().Include(c => c.Caller).Include(c => c.Callee);

    private static CallDto ToDto(CallRecord c)
    {
        var status = c.Status == CallStatus.Ringing && DateTimeOffset.UtcNow - c.StartedAt > RingTimeout
            ? CallStatus.Missed
            : c.Status;
        return new CallDto(
            c.Id, c.ChatId,
            c.CallerId, Name(c.Caller),
            c.CalleeId, Name(c.Callee),
            c.StartedAt, c.AnsweredAt, c.EndedAt, status.ToString());
    }

    private static string Name(user u) => u.DisplayName ?? u.Username ?? u.Email;
}
