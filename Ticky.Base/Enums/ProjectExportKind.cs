namespace Ticky.Base.Enums;

/// <summary>What a project export holds.</summary>
public enum ProjectExportKind
{
    /// <summary>
    /// The project's set-up: its boards with their columns and labels, without cards or people, so it can be shared
    /// and used to start new projects. A JSON file.
    /// </summary>
    [Display(Name = "Template")]
    Template,

    /// <summary>
    /// Everything, for a backup or a move to another Ticky: also the cards with their comments, attachments, subtasks,
    /// reminders, repeats, time records, links and history, and the members. A ZIP archive with the attachments' files.
    /// </summary>
    [Display(Name = "Full backup")]
    Full,
}
