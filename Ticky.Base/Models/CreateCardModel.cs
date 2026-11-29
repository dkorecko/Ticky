namespace Ticky.Base.Models;

public class CreateCardModel
{
    public string Text { get; set; } = string.Empty;

    /// <summary>Null leaves the new card at the default priority.</summary>
    public CardPriority? Priority { get; set; }

    /// <summary>Ids of the board's members the new card is assigned to.</summary>
    public HashSet<int> AssigneeIds { get; set; } = [];

    /// <summary>Ids of the board's labels the new card starts with.</summary>
    public HashSet<int> LabelIds { get; set; } = [];

    public DateTime? Deadline { get; set; }
}
