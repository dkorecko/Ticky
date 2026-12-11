using System.Text.Json;
using Ticky.Base.DTOs.ProjectExport;

namespace Ticky.Internal.Helpers;

/// <summary>
/// Whether a project export can be imported. Files are untrusted, so importing relies on what's checked here; exports are
/// checked as well, so there is no backup that can't be imported.
/// </summary>
public static class ProjectExportValidator
{
    /// <summary>
    /// What makes the file nothing this Ticky can read, or null. Checked before reading the rest, which in another file,
    /// or a newer version of the format, may look like anything.
    /// </summary>
    public static string? Check(ProjectExportSerializer.Header header)
    {
        if (header.Format is not { ValueKind: JsonValueKind.String } format
            || format.GetString() != Constants.ProjectExport.FORMAT
            || header.Version is not { ValueKind: JsonValueKind.Number } number
            || !number.TryGetInt32(out var version)
            || version < 1)
            return "The file isn't a Ticky project export. To import a Trello board, choose Add new board in a project, then Import existing board.";

        if (version > Constants.ProjectExport.VERSION)
            return $"The file was exported by a newer version of Ticky (format version {version}). Update Ticky to import it.";

        return null;
    }

    /// <summary>
    /// What makes the file impossible to import as it is, or null. References to things that aren't there (a label, a
    /// person) are no problem: importing leaves them out. Neither are blank names, which boards from Trello can have.
    /// </summary>
    public static string? Check(ProjectExportDTO content)
    {
        if (!Enum.IsDefined(content.Kind) || HasEmptyEntry(content))
            return "The file isn't a Ticky project export.";

        // The name and the members stay in memory while the dialog is open.
        if (content.Name.Length > 10_000)
            return "The project's name is too long.";

        if (content.People.Count > Constants.ProjectExport.MAX_PEOPLE)
            return $"The file has more than {Constants.ProjectExport.MAX_PEOPLE} people.";

        if (content.People.Any(x => x.DisplayName.Length > 1_000 || x.Email?.Length > Constants.Limits.MAX_EMAIL_LENGTH))
            return "Someone's name or e-mail address in the file is too long.";

        var columns = content.Boards.SelectMany(x => x.Columns).ToList();
        var cards = columns.SelectMany(x => x.Cards).ToList();

        // Shown by name, which an undefined value (e.g. two names joined by a comma) doesn't have.
        if (cards.SelectMany(x => x.Activities).Any(HasUnknownValue))
            return "An activity in the file has a value this Ticky doesn't know.";

        var duplicate =
            Duplicate("people", content.People.Select(x => x.Id))
            ?? Duplicate("labels", content.Boards.SelectMany(x => x.Labels).Select(x => x.Id))
            ?? Duplicate("columns", columns.Select(x => x.Id))
            ?? Duplicate("cards", cards.Select(x => x.Id));

        if (duplicate is not null)
            return duplicate;

        foreach (var board in content.Boards)
        {
            var boardName = board.Name.Trim();

            if (BoardService.ValidateCode(board.Code) is { } invalidCode)
                return $"Board \"{boardName}\": {invalidCode.Message}";

            if (BoardService.ValidateArchiveDays(board.ArchiveDoneCardsAfterDays) is { } invalidDays)
                return $"Board \"{boardName}\": {invalidDays.Message}";

            foreach (var label in board.Labels)
            {
                if (ColorHelper.ParseColorInputValue(label.TextColor) is null || ColorHelper.ParseColorInputValue(label.BackgroundColor) is null)
                    return $"The colors of label \"{label.Name.Trim()}\" on board \"{boardName}\" must be like #DC2626.";
            }

            foreach (var column in board.Columns)
            {
                if (column.MaxCards < 0)
                    return $"Column \"{column.Name.Trim()}\" on board \"{boardName}\" can't hold fewer than 0 cards.";

                if (!Enum.IsDefined(column.NewCardPlacement))
                    return $"Column \"{column.Name.Trim()}\" on board \"{boardName}\" has an unknown card placement.";

                if (column.Cards.SelectMany(x => x.Comments).Any(x => AttachmentService.CheckFileCount(x.Attachments.Count) is not null))
                    return $"A comment in column \"{column.Name.Trim()}\" on board \"{boardName}\" has more than {Constants.Limits.MAX_FILES} files.";

                if (column.Cards.Any(x => !Enum.IsDefined(x.Priority)))
                    return $"A card in column \"{column.Name.Trim()}\" on board \"{boardName}\" has an unknown priority.";
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a list has a null in it, like <c>"cards": [null]</c>. The serializer refuses nulls for lists and names
    /// themselves, but not for what's in a list.
    /// </summary>
    private static bool HasEmptyEntry(ProjectExportDTO content) =>
        content.People.Contains(null!)
        || content.Members.Contains(null!)
        || content.Links.Contains(null!)
        || content.Boards.Contains(null!)
        || content.Boards.Any(board =>
            board.Members.Contains(null!)
            || board.Labels.Contains(null!)
            || board.Columns.Contains(null!)
            || board.Columns.Any(column =>
                column.Cards.Contains(null!)
                || column.Cards.Any(card =>
                    card.Subtasks.Contains(null!)
                    || card.Comments.Contains(null!)
                    || card.Comments.Any(comment => comment.Attachments.Contains(null!))
                    || card.Attachments.Contains(null!)
                    || card.TimeRecords.Contains(null!)
                    || card.Activities.Contains(null!))));

    private static bool HasUnknownValue(Activity activity) =>
        activity.GetType().GetProperties().Any(property =>
            (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) is { IsEnum: true } type
            && property.GetValue(activity) is { } value
            && !Enum.IsDefined(type, value));

    /// <summary>A message if two things of a kind share an id. 0 is no id, for things nothing refers to.</summary>
    private static string? Duplicate(string things, IEnumerable<int> ids)
    {
        var seen = new HashSet<int>();
        var twice = ids.Where(x => x != 0).FirstOrDefault(x => !seen.Add(x));

        return twice == 0 ? null : $"Two {things} in the file have the id {twice}.";
    }
}
