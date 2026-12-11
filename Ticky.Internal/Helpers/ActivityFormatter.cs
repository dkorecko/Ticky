using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ticky.Base.Converters;

namespace Ticky.Internal.Helpers;

/// <summary>
/// Builds the text shown for an activity from its data. This is the only place activity wording lives, so it is
/// where localization would plug in.
/// </summary>
public static class ActivityFormatter
{
    /// <summary>
    /// HTML describing what happened, without the person's name, e.g. "<b>added</b> label <b>Bug</b>".
    /// Every value is escaped.
    /// </summary>
    public static string ToHtml(this Activity activity) =>
        activity.LegacyText is { } legacy
            ? LegacyToHtml(legacy)
            : Describe(activity, verb => $"<b>{verb}</b>", value => $"<b>{WebUtility.HtmlEncode(value ?? "?")}</b>");

    /// <summary>
    /// Whether Ticky did it on its own rather than the person it's stored under, so the text names no one: show it
    /// without the person's name. The person is kept for the record, e.g. the card's creator.
    /// </summary>
    public static bool IsAutomatic(this Activity activity) => activity is AutoArchivedActivity;

    /// <summary>
    /// Plain text describing what happened, without the person's name, e.g. "added label Bug". For the API, where the
    /// reader isn't a browser.
    /// </summary>
    public static string ToText(this Activity activity) =>
        activity.LegacyText is { } legacy
            ? WebUtility.HtmlDecode(HtmlMarkup.Replace(legacy, string.Empty))
            : Describe(activity, verb => verb, value => value ?? "?");

    /// <summary>
    /// What the activity recorded, as its own properties by name, e.g. <c>LabelId</c> and <c>LabelName</c> for a label
    /// added. Empty for kinds that record nothing more, like a comment posted.
    /// </summary>
    public static Dictionary<string, object?> ToDetails(this Activity activity) =>
        DetailProperties
            .GetOrAdd(activity.GetType(), type => type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(x => x.DeclaringType != typeof(Activity) && x.GetCustomAttribute<JsonIgnoreAttribute>() is null)
                .Where(x => !x.GetGetMethod()!.IsVirtual)
                .ToArray())
            .ToDictionary(x => x.Name, x => x.GetValue(activity));

    /// <summary>
    /// Markup in old activity text, as a browser reads it: a whole comment (up to "--&gt;", or the end if it's never
    /// closed), a tag with its attributes (a "&gt;" inside quotes doesn't end it), or a declaration. A "&lt;" followed by
    /// anything else, as in "1 &lt; 2 &gt; 0", is text to a browser, so it's kept.
    /// </summary>
    private static readonly Regex HtmlMarkup = new(
        """<!--[\s\S]*?(?:-->|$)|</?[A-Za-z][^\s/>]*(?:[^>"']|"[^"]*"|'[^']*')*>|<[!?][^>]*>"""
    );

    /// <summary>
    /// Old activity text as safe HTML. It was stored as HTML, with the names people typed put in as they were, so it
    /// may hold any markup. Only its exact bold tags are kept; other markup is removed, and the text is escaped.
    /// </summary>
    private static string LegacyToHtml(string legacy)
    {
        var html = new StringBuilder();
        var textStart = 0;

        foreach (Match markup in HtmlMarkup.Matches(legacy))
        {
            html.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(legacy[textStart..markup.Index])));

            if (markup.Value is "<b>" or "</b>")
                html.Append(markup.Value);

            textStart = markup.Index + markup.Length;
        }

        return html.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(legacy[textStart..]))).ToString();
    }

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> DetailProperties = new();

    /// <summary>The wording of every kind of activity, with the action word and the values shaped by the caller.</summary>
    private static string Describe(Activity activity, Func<string, string> B, Func<string?, string> V)
    {
        return activity switch
        {
            CardMovedActivity x when x.FromColumnName is null => $"{B("moved")} the card to {V(x.ToColumnName)}",
            CardMovedActivity x => $"{B("moved")} the card from {V(x.FromColumnName)} to {V(x.ToColumnName)}",

            TitleChangedActivity { OldTitle: not null, NewTitle: not null } x =>
                $"{B("changed")} the title from {V(x.OldTitle)} to {V(x.NewTitle)}",
            TitleChangedActivity => $"{B("changed")} the title",
            DescriptionChangedActivity => $"{B("changed")} the description",
            CommentPostedActivity => $"{B("posted")} a comment",
            PriorityChangedActivity x => $"{B("changed")} the priority to {V(x.Priority?.ToString())}",
            DeadlineSetActivity x => $"{B("set")} the deadline for {V(Date(x.Deadline))}",
            DeadlineRemovedActivity => $"{B("deleted")} the deadline",
            SnoozedActivity x => $"{B("snoozed")} this card until {V(Date(x.Until))}",
            UnsnoozedActivity => $"{B("unsnoozed")} this card",
            ArchivedActivity => $"{B("archived")} this card",
            UnarchivedActivity => $"{B("unarchived")} this card",
            AutoArchivedActivity => $"This card {B("was archived automatically")} after the board's set number of days in a done column",
            RepeatSetActivity x => $"{B("set up card repeat")} for this card for {V(x.RepeatType?.GetDisplayName())}",
            RepeatDisabledActivity => $"{B("turned repeating off")} for this card",

            AssigneeAddedActivity { IsSelf: true } => $"{B("joined")} the card",
            AssigneeAddedActivity x => $"{B("added")} the user {V(x.AssigneeName)} as an assignee",
            AssigneeRemovedActivity { IsSelf: true } => $"{B("left")} the card",
            AssigneeRemovedActivity x => $"{B("removed")} the user {V(x.AssigneeName)} from the assignees",

            SubtaskAssigneeAddedActivity { SubtaskText: null } x =>
                $"{B("added")} the user {V(x.AssigneeName)} as a subtask assignee",
            SubtaskAssigneeAddedActivity x =>
                $"{B("added")} the user {V(x.AssigneeName)} as an assignee of subtask {V(x.SubtaskText)}",
            SubtaskAssigneeRemovedActivity { SubtaskText: null } x =>
                $"{B("removed")} the user {V(x.AssigneeName)} from the subtask assignees",
            SubtaskAssigneeRemovedActivity x =>
                $"{B("removed")} the user {V(x.AssigneeName)} from the assignees of subtask {V(x.SubtaskText)}",

            LabelAddedActivity x => $"{B("added")} label {V(x.LabelName)}",
            LabelRemovedActivity x => $"{B("removed")} label {V(x.LabelName)}",

            ReminderAddedActivity x => $"{B("added")} a reminder for {V(Date(x.At))}",
            ReminderRemovedActivity x => $"{B("deleted")} the reminder at {V(Date(x.At))}",

            SubtaskAddedActivity x => $"{B("added")} subtask {V(x.SubtaskText)}",
            SubtaskEditedActivity x => $"{B("edited")} subtask {V(x.OldSubtaskText)} to {V(x.SubtaskText)}",
            SubtaskCompletionChangedActivity x =>
                $"{B("marked")} the subtask {V(x.SubtaskText)} as {V(x.Completed == true ? "completed" : "to be done")}",
            SubtaskDeletedActivity x => $"{B("deleted")} subtask {V(x.SubtaskText)}",

            AttachmentUploadedActivity x => $"{B("uploaded")} file named {V(x.FileName)}",
            AttachmentDeletedActivity x => $"{B("deleted")} file named {V(x.FileName)}",

            TimeRecordAddedActivity x => $"{B("added")} a time record for {V(x.Duration?.ToElapsedString())}",
            TimeRecordChangedActivity x =>
                $"{B("changed")} the time record from {V(x.OldDuration?.ConvertToString())} to {V(x.Duration?.ConvertToString())}",
            TimeRecordDeletedActivity x => $"{B("deleted")} time record of {V(x.Duration?.ToElapsedString())}",

            LinkAddedActivity x => $"{B("added")} a linked issue {V(x.RelatedCardCode)} with {V(x.Category)} relationship",
            LinkRemovedActivity x => $"{B("deleted")} a linked issue {V(x.RelatedCardCode)} with {V(x.Category)} relationship",
            RepeatedFromActivity x => $"{B("was repeated")} from card {V(x.RelatedCardCode)}",
            RepeatCardCreatedActivity x => $"{B("created")} repeat card {V(x.RelatedCardCode)}",

            _ => string.Empty,
        };
    }

    private static string? Date(DateTime? value) => value?.ToReadableStringWithTime();
}
