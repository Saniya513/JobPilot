namespace JobPilot.Api.Models;

/// <summary>
/// A saved Claude answer. The key is a hash of the request (task, model and input text),
/// so asking the same question twice returns the saved answer instead of paying for a new call.
/// </summary>
public class AiCacheEntry
{
    public int Id { get; set; }

    /// <summary>SHA-256 of task + model + inputs, hex encoded.</summary>
    public required string Key { get; set; }

    /// <summary>What the answer is for, e.g. "match" or "job-import". Handy when reading the table.</summary>
    public required string Kind { get; set; }

    /// <summary>The answer as JSON.</summary>
    public required string ResultJson { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>How many Claude calls one user made on one day (UTC). Used to enforce the daily limit.</summary>
public class AiUsage
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}
