namespace JobPilot.Api.Services;

/// <summary>
/// Today's date where the user is. Follow-ups are due on a date, not at a time, so "overdue" means the due date
/// is before the user's today. The board sends its time zone in the X-Time-Zone header (for example America/Toronto);
/// without it, or with one the server doesn't know, UTC is used.
/// </summary>
public class UserToday(IHttpContextAccessor http, TimeProvider clock)
{
    public const string Header = "X-Time-Zone";

    /// <summary>Midnight at the start of the user's today, as a UTC-kind date to compare with stored due dates.</summary>
    public DateTime Date => DateTime.SpecifyKind(LocalNow().Date, DateTimeKind.Utc);

    private DateTime LocalNow()
    {
        var now = clock.GetUtcNow();
        var zoneId = http.HttpContext?.Request.Headers[Header].ToString();
        if (string.IsNullOrWhiteSpace(zoneId)) return now.UtcDateTime;
        try
        {
            return TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zoneId.Trim())).DateTime;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return now.UtcDateTime;
        }
    }

    /// <summary>A due date as stored: the date the user picked, at midnight, UTC kind.</summary>
    public static DateTime DueDate(DateTime picked) => DateTime.SpecifyKind(picked.Date, DateTimeKind.Utc);
}
