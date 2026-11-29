namespace Ticky.Base.Entities;

/// <summary>
/// A file on a card. A file posted with a comment is one too (so the card's access rules, downloads and clean-up cover
/// it), but it's shown with its comment rather than in the card's attachments.
/// </summary>
public class Attachment : AbstractDbEntity
{
    public required string FileName { get; set; }

    public required string OriginalName { get; set; }

    public required int CardId { get; set; }

    public virtual Card Card { get; set; } = null!;

    /// <summary>The comment the file was posted with; null for a file attached to the card itself.</summary>
    public int? CommentId { get; set; }

    /// <summary>Left out of the board export, which would repeat the comment with each of its files.</summary>
    [JsonIgnore]
    public virtual Comment? Comment { get; set; }

    /// <summary>Whether a file of this name is shown as an image, with a preview.</summary>
    public static bool IsImageFile(string fileName) =>
        Constants.Attachments.IMAGE_FILE_EXTENSIONS.Contains(Path.GetExtension(fileName));
}
