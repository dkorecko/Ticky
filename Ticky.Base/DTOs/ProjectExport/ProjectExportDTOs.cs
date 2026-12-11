using Ticky.Base.Entities;
using Ticky.Base.Entities.Owned;

namespace Ticky.Base.DTOs.ProjectExport;

/// <summary>
/// A project as Ticky exports it and imports it again: a template's whole file, or <c>project.json</c> in a full
/// backup's ZIP archive, next to the attachments' files.
/// </summary>
/// <remarks>
/// Things refer to each other by the ids they had where they were exported: a card's labels by the labels' ids, an
/// author by their id in <see cref="People"/>, a link by the cards' ids. Importing gives everything new ids, so an id
/// only has to be unique among things of its kind in the file, and something nothing refers to needs none. Lists are in
/// order: boards and columns left to right, cards and subtasks top to bottom.
/// </remarks>
public sealed record ProjectExportDTO
{
    /// <summary>Always <see cref="Constants.ProjectExport.FORMAT"/>.</summary>
    public required string Format { get; init; }

    /// <summary>The version of the format; see <see cref="Constants.ProjectExport.VERSION"/>.</summary>
    public required int Version { get; init; }

    public required ProjectExportKind Kind { get; init; }

    public DateTime? ExportedAt { get; init; }

    public required string Name { get; init; }

    /// <summary>Everyone the project mentions: its members, authors, assignees. Empty in a template.</summary>
    public List<ExportPersonDTO> People { get; init; } = [];

    public List<ExportMemberDTO> Members { get; init; } = [];

    public List<ExportBoardDTO> Boards { get; init; } = [];

    /// <summary>
    /// Links between the project's cards. Each relationship is there once for each card, from its side, e.g. "blocks"
    /// on one card and "is blocked by" on the other.
    /// </summary>
    public List<ExportLinkDTO> Links { get; init; } = [];
}

/// <summary>Someone the project mentions. Importing finds their account by the e-mail address.</summary>
public sealed record ExportPersonDTO
{
    public required int Id { get; init; }

    public required string DisplayName { get; init; }

    public string? Email { get; init; }
}

public sealed record ExportMemberDTO
{
    /// <summary>The person's id in <see cref="ProjectExportDTO.People"/>.</summary>
    public required int UserId { get; init; }

    public bool IsAdmin { get; init; }

    public DateTime? AddedAt { get; init; }
}

public sealed record ExportBoardDTO
{
    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    /// <summary>What its cards' keys start with, 1 to 5 upper-case letters like <c>TKY</c>.</summary>
    public required string Code { get; init; }

    public bool DisableSortingAnimations { get; init; }

    /// <summary>After how many days in a done column cards are archived; 0 for never. Missing in older backups.</summary>
    public int ArchiveDoneCardsAfterDays { get; init; }

    /// <summary>
    /// The board's own members. The project's members can open it anyway; a board membership of theirs sets their role
    /// on this board.
    /// </summary>
    public List<ExportMemberDTO> Members { get; init; } = [];

    public List<ExportLabelDTO> Labels { get; init; } = [];

    public List<ExportColumnDTO> Columns { get; init; } = [];
}

public sealed record ExportLabelDTO
{
    public int Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Like <c>#FFFFFF</c>.</summary>
    public required string TextColor { get; init; }

    /// <summary>Like <c>#DC2626</c>.</summary>
    public required string BackgroundColor { get; init; }
}

public sealed record ExportColumnDTO
{
    public int Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The most cards the column holds; 0 for no limit.</summary>
    public int MaxCards { get; init; }

    /// <summary>Whether its cards count as finished.</summary>
    public bool Finished { get; init; }

    /// <summary>Whether its cards aren't ready to be worked on yet, so Your work leaves them out.</summary>
    public bool NotReady { get; init; }

    public bool Collapsed { get; init; }

    public CardPlacement NewCardPlacement { get; init; } = CardPlacement.Bottom;

    public List<ExportCardDTO> Cards { get; init; } = [];
}

public sealed record ExportCardDTO
{
    public int Id { get; init; }

    /// <summary>The number in its key, like 12 in <c>TKY-12</c>. 0, or one another card has, gets the next free one.</summary>
    public int Number { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public CardPriority Priority { get; init; } = CardPriority.Normal;

    public DateTime? Deadline { get; init; }

    /// <summary>Whether the deadline reminder was sent.</summary>
    public bool DeadlineProcessed { get; init; }

    public bool Flagged { get; init; }

    public DateTime? SnoozedUntil { get; init; }

    /// <summary>When the card was archived; null if it isn't.</summary>
    public DateTime? ArchivedAt { get; init; }

    public int? CreatedById { get; init; }

    public DateTime? CreatedAt { get; init; }

    /// <summary>Ids of labels on the card's board.</summary>
    public List<int> LabelIds { get; init; } = [];

    public List<int> AssigneeIds { get; init; } = [];

    public List<ExportSubtaskDTO> Subtasks { get; init; } = [];

    /// <summary>When reminders are mailed.</summary>
    public List<DateTime> Reminders { get; init; } = [];

    /// <summary>How the card repeats. Its target column is one of the file's; none for the card's own column.</summary>
    public RepeatInfo? Repeat { get; init; }

    public List<ExportCommentDTO> Comments { get; init; } = [];

    /// <summary>The card's own files, not those posted with comments.</summary>
    public List<ExportAttachmentDTO> Attachments { get; init; } = [];

    public List<ExportTimeRecordDTO> TimeRecords { get; init; } = [];

    /// <summary>
    /// The card's history, oldest first, each entry with its <c>kind</c> (e.g. <c>CardMoved</c>), <c>userId</c>,
    /// <c>createdAt</c> and what it recorded. Ids in it refer to things in the file like everywhere else.
    /// </summary>
    public List<Activity> Activities { get; init; } = [];
}

public sealed record ExportSubtaskDTO
{
    public required string Text { get; init; }

    public bool Completed { get; init; }

    public List<int> AssigneeIds { get; init; } = [];
}

/// <summary>A comment, with text, files or both.</summary>
public sealed record ExportCommentDTO
{
    public required string Text { get; init; }

    public int? AuthorId { get; init; }

    public DateTime? CreatedAt { get; init; }

    /// <summary>Files posted with the comment. They aren't among the card's own.</summary>
    public List<ExportAttachmentDTO> Attachments { get; init; } = [];
}

public sealed record ExportAttachmentDTO
{
    /// <summary>The file's name as it was uploaded.</summary>
    public required string Name { get; init; }

    /// <summary>Where the file is in the backup's archive, like <c>attachments/12.pdf</c>.</summary>
    public required string File { get; init; }

    public DateTime? CreatedAt { get; init; }
}

public sealed record ExportTimeRecordDTO
{
    public int? UserId { get; init; }

    public required DateTime StartedAt { get; init; }

    /// <summary>None for a timer that was running; importing stops it at the time of the export.</summary>
    public DateTime? EndedAt { get; init; }
}

public sealed record ExportLinkDTO
{
    public required int CardId { get; init; }

    public required int LinkedCardId { get; init; }

    /// <summary>The relationship as seen from <see cref="CardId"/>, e.g. "blocks".</summary>
    public required string Category { get; init; }
}
