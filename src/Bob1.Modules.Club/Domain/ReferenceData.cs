namespace Bob1.Modules.Club.Domain;

// Plain reference data: no business rules, so no ceremony.
internal sealed class Division
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";   // "U13 M"
    public string Category { get; set; } = ""; // U11, U13, U15, U17, U18, Senior
    public string Gender { get; set; } = "";   // Masculin, Féminin, Mixte
    public bool IsActive { get; set; } = true;
}

internal sealed class Team
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public Guid DivisionId { get; set; }
    /// <summary>The coach's name: copied from the account for a team that uses the app, a free typed name (or empty) otherwise.</summary>
    public string? CoachName { get; set; }
    /// <summary>The coach's account: required (Staff role) when the team uses the app, null for a team outside the app.</summary>
    public Guid? CoachUserId { get; set; }
    public string? LogoUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid? TrainingVenueId { get; set; }  // Foreign key to Venue
    /// <summary>False: the team's people do not use the app (no chat group for it, and its coach can be a free name).</summary>
    public bool UsesApp { get; set; } = true;
}

internal sealed class Venue
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
}

/// <summary>A club season (1 Sept → 31 Aug). Created automatically; "current" is derived from today's date.</summary>
internal sealed class ClubSeason
{
    public string Label { get; set; } = default!;   // "2026-2027"
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }

    public static ClubSeason For(string label) => new() { Label = label, StartsOn = Season.StartsOn(label), EndsOn = Season.EndsOn(label) };
}
