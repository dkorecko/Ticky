namespace Ticky.Base.Entities;

public class User : IdentityUser<int>, IDbEntry, IDeletable
{
    [NotMapped]
    public string Name
    {
        get => DisplayName;
    }

    public virtual Code? EmailVerificationCode { get; set; }

    public virtual List<ProjectMembership> ProjectMemberships { get; set; } = [];

    public virtual List<BoardMembership> BoardMemberships { get; set; } = [];

    public virtual List<Card> CreatedCards { get; set; } = [];

    public virtual List<Comment> CreatedComments { get; set; } = [];

    public virtual List<Card> AssignedTo { get; set; } = [];

    public virtual List<Activity> Activities { get; set; } = [];

    public virtual List<TimeRecord> TimeRecords { get; set; } = [];

    public virtual List<LastVisit> LastVisits { get; set; } = [];

    public virtual List<Favorite> Favorites { get; set; } = [];

    public virtual List<Subtask> Subtasks { get; set; } = [];

    public virtual List<ApiToken> ApiTokens { get; set; } = [];

    /// <summary>The characters a chosen user name may contain. Leaving out <c>@</c> keeps user names and e-mails apart.</summary>
    public const string USER_NAME_PATTERN = "^[A-Za-z0-9._-]+$";

    /// <summary>
    /// Whether the person chose a user name to sign in with. Otherwise <see cref="IdentityUser{TKey}.UserName"/> holds
    /// their e-mail address, which they sign in with, and it follows the address when that changes.
    /// </summary>
    [NotMapped]
    public bool HasOwnUserName => UserName is not null && !UserName.Contains('@');

    /// <summary>The user name the person chose, or null when they sign in with their e-mail address.</summary>
    [NotMapped]
    public string? OwnUserName => HasOwnUserName ? UserName : null;

    public required string DisplayName { get; set; }

    public bool InstantDelete { get; set; }

    public bool AutomaticCardEdit { get; set; }

    public bool AutomaticDeadlineReminder { get; set; }

    public bool AutomaticAssign { get; set; }

    public CardSize CardSize { get; set; }

    public string? ProfilePictureFileName { get; set; }

    public int? LastVisitedBoardId { get; set; }

    public bool NeedsNewCredentials { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public int? LastViewedInformation { get; set; }

    public DateTime? InformationSnoozeUntil { get; set; }
}
