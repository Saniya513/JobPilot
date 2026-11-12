namespace JobPilot.Api.Models;

/// <summary>The stage an application is in. Ordered roughly by how far it has progressed.</summary>
public enum ApplicationStatus
{
    Saved,
    Applied,
    Screening,
    Interviewing,
    Offer,
    Accepted,
    Rejected,
    Withdrawn
}
