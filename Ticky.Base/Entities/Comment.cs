namespace Ticky.Base.Entities;

public class Comment : AbstractDbEntity
{
    /// <summary>Can be empty when the comment has files.</summary>
    public required string Text { get; set; }
    public required int CreatedById { get; set; }
    public virtual User CreatedBy { get; set; } = null!;
    public required int CardId { get; set; }
    public virtual Card Card { get; set; } = null!;

    /// <summary>
    /// Files posted with the comment. They are attachments of the card too, with this comment set, and the board export
    /// lists them there only.
    /// </summary>
    [JsonIgnore]
    public virtual List<Attachment> Attachments { get; set; } = [];
}
