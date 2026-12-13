using System.Globalization;

namespace AeroChat.Models;

/// <summary>
/// Decides how a list of messages is drawn: where a day separator goes and which
/// consecutive messages of one author are grouped together.
/// </summary>
public static class MessageLayout
{
    /// <summary>Messages of one author closer together than this form one group.</summary>
    public static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(5);

    // The interface is in English, so dates are too, whatever the system language.
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Sets the layout properties of every message. Messages must be in chronological order.</summary>
    /// <param name="today">The local date "Today" refers to.</param>
    public static void Apply(IReadOnlyList<Message> messages, bool isGroupChat, DateTime today)
    {
        Message? previous = null;
        var previousDay = DateTime.MinValue;

        foreach (var message in messages)
        {
            var day = LocalDay(message.SentAt);
            var startsDay = previous is null || day != previousDay;
            var joinsPrevious = previous is not null
                && !startsDay
                && previous.SenderId == message.SenderId
                && (message.SentAt - previous.SentAt).Duration() <= GroupWindow;

            message.ShowDateHeader = startsDay;
            message.DateHeaderText = startsDay ? FormatDay(day, today) : string.Empty;
            message.JoinsPrevious = joinsPrevious;
            message.ShowSenderName = isGroupChat && !message.IsOutgoing && !joinsPrevious;

            if (previous is not null)
            {
                previous.JoinsNext = joinsPrevious;
            }

            previous = message;
            previousDay = day;
        }

        if (previous is not null)
        {
            previous.JoinsNext = false;
        }
    }

    /// <summary>"Today", "Yesterday", "December 12", or "December 12, 2025" for another year.</summary>
    public static string FormatDay(DateTime day, DateTime today)
    {
        day = day.Date;
        today = today.Date;

        if (day == today)
        {
            return "Today";
        }

        if (day == today.AddDays(-1))
        {
            return "Yesterday";
        }

        return day.Year == today.Year
            ? day.ToString("MMMM d", English)
            : day.ToString("MMMM d, yyyy", English);
    }

    /// <summary>
    /// Short time for the chat list: "09:31" today, "Yesterday", "Dec 10" this year,
    /// "12/30/25" for older years. Empty for a chat without messages.
    /// </summary>
    public static string FormatListTime(DateTimeOffset sentAt, DateTime today)
    {
        if (sentAt == default)
        {
            return string.Empty;
        }

        var local = sentAt.ToLocalTime();
        var day = local.Date;
        today = today.Date;

        if (day == today)
        {
            return local.ToString("HH:mm", English);
        }

        if (day == today.AddDays(-1))
        {
            return "Yesterday";
        }

        return day.Year == today.Year
            ? day.ToString("MMM d", English)
            : day.ToString("M/d/yy", English);
    }

    private static DateTime LocalDay(DateTimeOffset moment)
    {
        // An unset time cannot be converted to local time in every time zone.
        if (moment == default)
        {
            return DateTime.MinValue;
        }

        return moment.ToLocalTime().Date;
    }
}
