using System.Collections;
using System.Drawing;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Ticky.Base.DTOs.ProjectExport;
using Ticky.Base.Entities.Abstractions;
using AppConstants = Ticky.Base.Constants;

namespace Ticky.Units;

/// <summary>
/// Keeps full backups complete: whatever a project holds is either in the backup or left out on purpose, whatever is in
/// the backup comes back when it's imported, and backups made by earlier versions still can be.
/// </summary>
public class ProjectBackupCompletenessTest
{
    /// <summary>A kind of thing a project holds, and where its properties are in the backup.</summary>
    /// <param name="Dto">What the backup holds it as; null if it's one value there.</param>
    /// <param name="Exported">Properties in the backup, as "name" or "name=name there".</param>
    /// <param name="LeftOut">Properties left out on purpose: keys of what it's nested in, and others as commented.</param>
    private record Coverage(Type? Dto, string[] Exported, string[] LeftOut);

    private static readonly Dictionary<Type, Coverage> Covered = new()
    {
        // An imported project is a new one, so when it and its boards, columns and so on were created is when it's imported.
        [typeof(Project)] = new(typeof(ProjectExportDTO), ["Name"], ["Id", "CreatedAt"]),
        [typeof(ProjectMembership)] = new(typeof(ExportMemberDTO), ["UserId", "IsAdmin", "AddedAt"], ["Id", "ProjectId", "CreatedAt"]),
        [typeof(Board)] = new(typeof(ExportBoardDTO), ["Name", "Description", "Code", "DisableSortingAnimations", "ArchiveDoneCardsAfterDays"], ["Id", "ProjectId", "CreatedAt"]),
        [typeof(BoardMembership)] = new(typeof(ExportMemberDTO), ["UserId", "IsAdmin", "AddedAt"], ["Id", "BoardId", "CreatedAt"]),
        [typeof(Label)] = new(typeof(ExportLabelDTO), ["Id", "Name", "TextColor", "BackgroundColor"], ["BoardId", "CreatedAt"]),
        // Index is the place in the list.
        [typeof(Column)] = new(typeof(ExportColumnDTO), ["Id", "Name", "MaxCards", "Finished", "NotReady", "Collapsed", "NewCardPlacement"], ["BoardId", "Index", "CreatedAt"]),
        [typeof(Card)] = new(
            typeof(ExportCardDTO),
            ["Id", "Number", "Name", "Description", "Priority", "Deadline", "DeadlineProcessed", "Flagged", "SnoozedUntil", "ArchivedAt", "CreatedById", "CreatedAt"],
            ["ColumnId", "Index"]
        ),
        [typeof(RepeatInfo)] = new(typeof(RepeatInfo), ["Type", "Time", "Number", "Selected", "LastRepeat", "CardPlacement", "TargetColumnId"], ["CardId"]),
        [typeof(Subtask)] = new(typeof(ExportSubtaskDTO), ["Text", "Completed"], ["Id", "CardId", "Index", "CreatedAt"]),
        [typeof(Reminder)] = new(null, ["At"], ["Id", "CardId", "CreatedAt"]),
        [typeof(Comment)] = new(typeof(ExportCommentDTO), ["Text", "CreatedById=AuthorId", "CreatedAt"], ["Id", "CardId"]),
        // A comment's files are nested in it.
        [typeof(Attachment)] = new(typeof(ExportAttachmentDTO), ["FileName=File", "OriginalName=Name", "CreatedAt"], ["Id", "CardId", "CommentId"]),
        [typeof(TimeRecord)] = new(typeof(ExportTimeRecordDTO), ["UserId", "StartedAt", "EndedAt"], ["Id", "CardId", "CreatedAt"]),
        [typeof(CardLink)] = new(typeof(ExportLinkDTO), ["CardOneId=CardId", "CardTwoId=LinkedCardId", "Category"], ["Id", "CreatedAt"]),
        // Exported as they are, each kind with what it recorded, but never the HTML of old ones (see ProjectExportSerializer).
        [typeof(Activity)] = new(typeof(Activity), ["ActivityType", "UserId", "CreatedAt"], ["Id", "CardId", "LegacyText"]),
    };

    /// <summary>What people did with a board for themselves, which isn't part of the project.</summary>
    private static readonly Type[] Personal = [typeof(LastVisit), typeof(Favorite)];

    private TestDatabase _db = null!;
    private string[] _existingFiles = [];

    [SetUp]
    public async Task Setup()
    {
        _db = await TestDatabase.CreateAsync();
        Directory.CreateDirectory(AppConstants.SAVE_UPLOADED_FILES_PATH);
        _existingFiles = Directory.GetFiles(AppConstants.SAVE_UPLOADED_FILES_PATH);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var file in Directory.GetFiles(AppConstants.SAVE_UPLOADED_FILES_PATH).Except(_existingFiles))
            File.Delete(file);

        _db.Dispose();
    }

    [Test]
    public void EverythingAProjectHolds_IsExportedOrLeftOutOnPurpose()
    {
        using var db = _db.CreateDbContext();

        // What's deleted with a project is what it holds. Join tables (a card's labels) are lists on either side.
        var held = new HashSet<Type> { typeof(Project) };
        var types = db.Model.GetEntityTypes().Where(x => !x.HasSharedClrType && x.BaseType is null).ToList();
        int before;

        do
        {
            before = held.Count;

            foreach (var type in types.Where(x => x.GetForeignKeys().Any(key => key.DeleteBehavior == DeleteBehavior.Cascade && held.Contains(key.PrincipalEntityType.ClrType))))
                held.Add(type.ClrType);
        } while (held.Count > before);

        Assert.That(held.Except(Personal), Is.EquivalentTo(Covered.Keys), "Add a new kind of thing to the backup and to this list.");

        Assert.Multiple(() =>
        {
            foreach (var (type, coverage) in Covered)
            {
                var properties = db.Model.FindEntityTypes(type).First().GetProperties().Select(x => x.Name);
                var listed = coverage.Exported.Select(x => x.Split('=')[0]).Concat(coverage.LeftOut);
                Assert.That(properties, Is.EquivalentTo(listed), $"Add new properties of {type.Name} to the backup, or to this list as left out.");

                foreach (var name in coverage.Exported.Select(x => x.Split('=')[^1]))
                    Assert.That(coverage.Dto is null || coverage.Dto.GetProperty(name) is not null, Is.True, $"{coverage.Dto?.Name}.{name}");
            }
        });
    }

    [Test]
    public async Task EverythingInABackup_ComesBack()
    {
        await SeedEverythingAsync();

        var original = await ExportAsync(_db.ProjectId);
        using var file = (await ProjectImportFile.ReadAsync(new MemoryStream(original))).Value!;

        // Otherwise a value that doesn't come back could go unnoticed.
        var set = new HashSet<string>();
        using (var opened = await file.OpenAsync())
            CollectSet(opened.Content, set);

        var all = typeof(ProjectExportDTO).Assembly.GetTypes()
            .Where(x => x.Namespace == typeof(ProjectExportDTO).Namespace && x is { IsClass: true, IsNested: false })
            .Append(typeof(RepeatInfo))
            .SelectMany(x => x.GetProperties().Where(p => p.CanWrite).Select(p => $"{x.Name}.{p.Name}"));
        Assert.That(all.Except(set), Is.Empty, "Fill these in SeedEverythingAsync.");

        var restored = await ExportAsync(await ImportAsync(file));

        Assert.That(Text(Canonical(restored)), Is.EqualTo(Text(Canonical(original))));
    }

    /// <summary>
    /// The format's names come from the DTOs and, for repeats and activities, from the entities, so renaming a property
    /// would silently lose its value from every backup made before. This imports one kept from format version 1. If it
    /// fails, keep the name in the file (<c>[JsonPropertyName]</c>) or make a new version of the format that still reads
    /// this one; never change the kept file.
    /// </summary>
    [Test]
    public async Task BackupOfFormatVersion1_StillComesBack()
    {
        var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "project-backup-v1.json"));
        var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }

            Add(AppConstants.ProjectExport.MANIFEST_ENTRY, json);

            foreach (System.Text.RegularExpressions.Match match in Regex.Matches(json, @"""file"": ""([^""]+)"""))
                Add(match.Groups[1].Value, $"content of {match.Groups[1].Value}");
        }

        var backup = stream.ToArray();
        using var file = (await ProjectImportFile.ReadAsync(new MemoryStream(backup))).Value!;
        var restored = Canonical(await ExportAsync(await ImportAsync(file)));

        var lost = new List<string>();
        CollectLost(Canonical(backup), restored, "$", lost);
        Assert.That(lost, Is.Empty);
    }

    private async Task<byte[]> ExportAsync(int projectId)
    {
        var exporter = new ProjectExportService(_db.Factory, NullLogger<ProjectExportService>.Instance);
        var export = await exporter.ExportAsync(projectId, _db.ProjectAdminId, ProjectExportKind.Full);
        Assert.That(export.Succeeded, Is.True, export.Message);

        using var copy = new MemoryStream();
        await using var content = export.Value!.Content;
        await content.CopyToAsync(copy);
        return copy.ToArray();
    }

    private async Task<int> ImportAsync(ProjectImportFile file)
    {
        var importer = new ProjectImportService(_db.Factory, NullLogger<ProjectImportService>.Instance);
        var result = await importer.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });
        Assert.That(result.Value?.Notes, Is.Empty, result.Message);
        return result.Value!.ProjectId;
    }

    /// <summary>Notes what <paramref name="after"/> lacks or has differently. What it has in addition, from a newer format, is fine.</summary>
    private static void CollectLost(JsonNode? before, JsonNode? after, string path, List<string> lost)
    {
        if (before is JsonObject properties && after is JsonObject others)
        {
            foreach (var (key, value) in properties)
                CollectLost(value, others[key], $"{path}.{key}", lost);
        }
        else if (before is JsonArray items && after is JsonArray otherItems && items.Count == otherItems.Count)
        {
            for (var i = 0; i < items.Count; i++)
                CollectLost(items[i], otherItems[i], $"{path}[{i}]", lost);
        }
        else if (!JsonNode.DeepEquals(before, after))
            lost.Add($"{path}: {before?.ToJsonString()} became {after?.ToJsonString() ?? "nothing"}");
    }

    private static string Text(JsonNode node) => node.ToJsonString(new() { WriteIndented = true });

    /// <summary>Notes every property in the graph that has a value other than its type's default.</summary>
    private static void CollectSet(object value, HashSet<string> set)
    {
        foreach (var property in value.GetType().GetProperties().Where(x => x.CanWrite))
        {
            var child = property.GetValue(value);
            var type = property.PropertyType;

            if (child is null or "" or ICollection { Count: 0 } || (type.IsValueType && child.Equals(Activator.CreateInstance(type))))
                continue;

            set.Add($"{value.GetType().Name}.{property.Name}");

            if (child is string || type.IsValueType)
                continue;

            foreach (var item in child is IEnumerable items ? items.Cast<object>() : [child])
            {
                // Activities are entities, not part of the format's types.
                if (item is not Activity && !item.GetType().IsValueType)
                    CollectSet(item, set);
            }
        }
    }

    /// <summary>
    /// The backup's JSON with ids replaced by the names of what they stand for, and files by what's in them, so two can
    /// be compared.
    /// </summary>
    private static JsonObject Canonical(byte[] backup)
    {
        using var archive = new ZipArchive(new MemoryStream(backup), ZipArchiveMode.Read);

        string Read(string entry)
        {
            using var reader = new StreamReader(archive.GetEntry(entry)!.Open());
            return reader.ReadToEnd();
        }

        static IEnumerable<JsonNode> Items(JsonNode node, string list) => node[list]!.AsArray().Select(x => x!);
        static Dictionary<int, string> Names(IEnumerable<JsonNode> nodes, string name) => nodes.ToDictionary(x => (int)x["id"]!, x => (string)x[name]!);

        var root = JsonNode.Parse(Read(AppConstants.ProjectExport.MANIFEST_ENTRY))!.AsObject();
        var columnNodes = Items(root, "boards").SelectMany(x => Items(x, "columns")).ToList();

        var people = Names(Items(root, "people"), "email");
        var labels = Names(Items(root, "boards").SelectMany(x => Items(x, "labels")), "name");
        var columns = Names(columnNodes, "name");
        var cards = Names(columnNodes.SelectMany(x => Items(x, "cards")), "name");

        string Resolve(string key, JsonNode node) => key switch
        {
            "id" => string.Empty,
            "labelId" or "labelIds" => labels[(int)node],
            "fromColumnId" or "toColumnId" or "targetColumnId" => columns[(int)node],
            "cardId" or "linkedCardId" or "relatedCardId" => cards[(int)node],
            "userId" or "authorId" or "createdById" or "assigneeId" or "assigneeIds" => people[(int)node],
            "file" => Read((string)node!),
            _ => throw new InvalidOperationException($"What does {key} stand for?"),
        };

        void Walk(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var item in array)
                    Walk(item);
            }

            if (node is not JsonObject obj)
                return;

            foreach (var (key, value) in obj.ToList())
            {
                if (key.EndsWith("Ids"))
                    obj[key] = string.Join(", ", value!.AsArray().Select(x => Resolve(key, x!)).Order());
                else if (key is "id" or "file" || key.EndsWith("Id"))
                    obj[key] = Resolve(key, value!);
                else
                    Walk(value);
            }
        }

        Walk(root);
        root.Remove("exportedAt");

        // Whoever imports it joins the new project at that moment.
        foreach (var member in Items(root, "members"))
            member.AsObject().Remove("addedAt");

        foreach (var list in new[] { "people", "members", "links" })
            root[list] = new JsonArray([.. Items(root, list).Select(x => x.ToJsonString()).Order().Select(x => JsonNode.Parse(x))]);

        return root;
    }

    /// <summary>Fills every property a backup has, with people who can all open the board, and every kind of activity.</summary>
    private async Task SeedEverythingAsync()
    {
        using var db = _db.CreateDbContext();
        var at = DateTime.Today.AddDays(-3).AddHours(10);

        var board = await db.Boards.SingleAsync(x => x.Id == _db.BoardId);
        board.Description = "Plans";
        board.DisableSortingAnimations = true;
        board.ArchiveDoneCardsAfterDays = 30;
        (await db.Columns.SingleAsync(x => x.Id == _db.ColumnId)).NotReady = true;

        var done = new Column { Name = "Done", BoardId = board.Id, Index = 1, Finished = true, Collapsed = true, MaxCards = 4, NewCardPlacement = CardPlacement.Bottom };
        var bug = new Label { Name = "Bug", BoardId = board.Id, TextColor = Color.White, BackgroundColor = Color.FromArgb(220, 38, 38) };
        db.AddRange(done, bug);
        await db.SaveChangesAsync();

        var users = await db.Users.ToDictionaryAsync(x => x.Id);
        var card = await db.Cards.SingleAsync(x => x.Id == _db.CardIds[0]);

        card.Description = "Text";
        card.Priority = CardPriority.High;
        card.Deadline = at.AddDays(30);
        card.DeadlineProcessed = true;
        card.Flagged = true;
        card.SnoozedUntil = at.AddDays(20);
        card.ArchivedAt = at.AddDays(-1);
        card.Labels.Add(bug);
        card.Assignees.Add(users[_db.BoardMemberId]);
        card.Subtasks.Add(new Subtask { Text = "Check", Index = 0, CardId = card.Id, Completed = true, Assignees = { users[_db.ProjectMemberId] } });
        card.Reminders.Add(new Reminder { At = at.AddDays(40), CardId = card.Id });
        card.TimeRecords.Add(new TimeRecord { UserId = _db.BoardAdminId, CardId = card.Id, StartedAt = at, EndedAt = at.AddHours(1) });
        card.RepeatInfo = new RepeatInfo
        {
            Type = RepeatType.WeekDays,
            Time = new TimeOnly(9, 30),
            Number = 2,
            Selected = "Mon",
            LastRepeat = at,
            CardPlacement = CardPlacement.Bottom,
            TargetColumnId = done.Id,
        };

        Attachment NewAttachment(string name)
        {
            var stored = UploadHelper.CreateStoredFileName(AppConstants.SAVE_UPLOADED_FILES_PATH, name);
            File.WriteAllText(Path.Combine(AppConstants.SAVE_UPLOADED_FILES_PATH, stored), $"content of {name}");
            return new Attachment { CardId = card.Id, FileName = stored, OriginalName = name, CreatedAt = at };
        }

        card.Attachments.Add(NewAttachment("report.pdf"));
        card.Comments.Add(new Comment { Text = "Look", CreatedById = _db.ProjectMemberId, CardId = card.Id, CreatedAt = at, Attachments = { NewAttachment("shot.png") } });

        // Every value each kind records, so a new kind or value is covered without changing this.
        foreach (var type in Ticky.Internal.Data.DataContext.ActivityClasses.Where(x => x != typeof(GenericActivity)))
        {
            var activity = (Activity)Activator.CreateInstance(type)!;
            activity.UserId = _db.BoardMemberId;

            foreach (var property in type.GetProperties().Where(x => x.CanWrite && x.DeclaringType != typeof(Activity) && x.DeclaringType != typeof(AbstractDbEntity)))
            {
                var value = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

                property.SetValue(activity, property.Name switch
                {
                    "FromColumnId" => _db.ColumnId,
                    "ToColumnId" => done.Id,
                    "LabelId" => bug.Id,
                    "AssigneeId" => _db.ProjectMemberId,
                    "RelatedCardId" => _db.CardIds[1],
                    _ when value == typeof(string) => $"{type.Name} {property.Name}",
                    _ when value == typeof(bool) => true,
                    _ when value == typeof(DateTime) => at,
                    _ when value == typeof(TimeSpan) => TimeSpan.FromMinutes(90),
                    _ when value.IsEnum => Enum.GetValues(value).GetValue(1),
                    // The columns, which their ids point to.
                    _ when !value.IsValueType => null,
                    _ => throw new InvalidOperationException($"Give {type.Name}.{property.Name} a value, and have the export write it."),
                });
            }

            card.Activities.Add(activity);
        }

        db.CardLinks.AddRange(
            new CardLink { CardOneId = _db.CardIds[0], CardTwoId = _db.CardIds[1], Category = "blocks" },
            new CardLink { CardOneId = _db.CardIds[1], CardTwoId = _db.CardIds[0], Category = "is blocked by" }
        );

        await db.SaveChangesAsync();
    }
}
