using System.Drawing;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Ticky.Base.DTOs;
using Ticky.Base.DTOs.ProjectExport;
using Ticky.Base.Entities.Abstractions;
using Ticky.Internal.Data;
using AppConstants = Ticky.Base.Constants;

namespace Ticky.Units;

/// <summary>Exporting projects as templates and backups, and importing them again.</summary>
public class ProjectExportImportTest
{
    private static readonly byte[] AttachmentBytes = Encoding.UTF8.GetBytes("%PDF-1.4 the report");

    private TestDatabase _db = null!;
    private ProjectExportService _export = null!;
    private ProjectImportService _import = null!;
    private string[] _existingFiles = [];

    private static string FilesPath => AppConstants.SAVE_UPLOADED_FILES_PATH;

    [SetUp]
    public async Task Setup()
    {
        _db = await TestDatabase.CreateAsync();
        _export = new ProjectExportService(_db.Factory, NullLogger<ProjectExportService>.Instance);
        _import = new ProjectImportService(_db.Factory, NullLogger<ProjectImportService>.Instance);

        Directory.CreateDirectory(FilesPath);
        _existingFiles = Directory.GetFiles(FilesPath);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var file in Directory.GetFiles(FilesPath).Except(_existingFiles))
            File.Delete(file);

        _db.Dispose();
    }

    #region Export

    [TestCase("project member", OperationStatus.Forbidden)]
    [TestCase("board admin", OperationStatus.NotFound)]
    [TestCase("outsider", OperationStatus.NotFound)]
    public async Task Export_NotAProjectAdmin_Refused(string who, OperationStatus status)
    {
        var userId = who switch
        {
            "project member" => _db.ProjectMemberId,
            "board admin" => _db.BoardAdminId,
            _ => _db.OutsiderId,
        };

        foreach (var kind in Enum.GetValues<ProjectExportKind>())
            Assert.That((await _export.ExportAsync(_db.ProjectId, userId, kind)).Status, Is.EqualTo(status), kind.ToString());
    }

    [Test]
    public async Task Export_Template_HasTheSetUpButNoCardsOrPeople()
    {
        await SeedAsync();

        var export = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Template);
        await using var content = export.Value!.Content;
        var json = await new StreamReader(content).ReadToEndAsync();

        Assert.That(export.Value.ContentType, Is.EqualTo(ProjectExportService.JSON_CONTENT_TYPE));
        Assert.That(export.Value.FileName, Is.EqualTo("Project-template.json"));
        Assert.That(json, Does.Not.Contain("@test"));
        Assert.That(json, Does.Not.Contain("Card 1"));

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.That(root.GetProperty("format").GetString(), Is.EqualTo(AppConstants.ProjectExport.FORMAT));
        Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("Template"));
        Assert.That(root.GetProperty("people").GetArrayLength(), Is.Zero);
        Assert.That(root.GetProperty("members").GetArrayLength(), Is.Zero);

        var board = root.GetProperty("boards").EnumerateArray().Single();
        Assert.That(board.GetProperty("code").GetString(), Is.EqualTo("TST"));
        Assert.That(board.GetProperty("labels").EnumerateArray().Single().GetProperty("backgroundColor").GetString(), Is.EqualTo("#DC2626"));
        Assert.That(board.GetProperty("columns").EnumerateArray().Select(x => x.GetProperty("name").GetString()), Is.EqualTo(new[] { "To do", "Done" }));
        Assert.That(board.GetProperty("columns").EnumerateArray().All(x => x.GetProperty("cards").GetArrayLength() == 0), Is.True);
    }

    [Test]
    public async Task Export_Full_IsAnArchiveWithTheProjectAndTheAttachmentsFiles()
    {
        await SeedAsync();

        var export = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full);
        await using var content = export.Value!.Content;
        using var archive = new ZipArchive(content, ZipArchiveMode.Read);

        Assert.That(export.Value.ContentType, Is.EqualTo(ProjectExportService.ZIP_CONTENT_TYPE));
        Assert.That(export.Value.FileName, Does.Match(@"^Project-backup-\d{4}-\d{2}-\d{2}\.zip$"));
        Assert.That(archive.Entries.Select(x => x.FullName), Is.EquivalentTo(new[] { "project.json", $"attachments/{await AttachmentIdAsync("report.pdf")}.pdf", $"attachments/{await AttachmentIdAsync("sketch.png")}.png" }));

        using var json = new StreamReader(archive.GetEntry("project.json")!.Open());
        var text = await json.ReadToEndAsync();

        // Old activities are only their HTML text, which the export never carries.
        Assert.That(text, Does.Not.Contain("legacy"));
        Assert.That(text, Does.Not.Contain("<b>old</b>"));
        Assert.That(text, Does.Not.Contain("passwordHash").IgnoreCase);
    }

    [Test]
    public void FileName_KeepsOnlySafeCharacters() =>
        Assert.That(ProjectExportService.FileName("../Web site: 2026/Q4?", ProjectExportKind.Template, DateTime.Now), Is.EqualTo("___Web site_ 2026_Q4_-template.json"));

    #endregion

    #region Round trip

    [Test]
    public async Task Import_FullBackupWithMembers_RestoresEverything()
    {
        var doneColumnId = await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Full);

        var result = await _import.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });

        Assert.That(result.Succeeded, Is.True, result.Message);
        Assert.That(result.Value!.Notes, Is.Empty);

        var project = await LoadAsync(result.Value.ProjectId);
        Assert.That(project.Id, Is.Not.EqualTo(_db.ProjectId));
        Assert.That(project.Name, Is.EqualTo("Project"));
        Assert.That(project.Memberships.Select(x => (x.UserId, x.IsAdmin)), Is.EquivalentTo(new[] { (_db.ProjectAdminId, true), (_db.ProjectMemberId, false) }));

        var board = project.Boards.Single();
        Assert.That(board.Id, Is.Not.EqualTo(_db.BoardId));
        Assert.That(board.Code, Is.EqualTo("TST"));
        Assert.That(board.Memberships.Select(x => (x.UserId, x.IsAdmin)), Is.EquivalentTo(new[] { (_db.BoardAdminId, true), (_db.BoardMemberId, false) }));

        var columns = board.Columns.OrderBy(x => x.Index).ToList();
        Assert.That(columns.Select(x => (x.Name, x.Finished)), Is.EqualTo(new[] { ("To do", false), ("Done", true) }));

        var label = board.Labels.Single();
        Assert.That(label.Name, Is.EqualTo("Bug"));
        Assert.That(label.BackgroundColor.ToArgb(), Is.EqualTo(Color.FromArgb(220, 38, 38).ToArgb()));

        var cards = columns[0].Cards.OrderBy(x => x.Index).ToList();
        Assert.That(cards.Select(x => (x.Name, x.Number)), Is.EqualTo(new[] { ("Card 1", 1), ("Card 2", 2), ("Card 3", 3) }));

        var card = cards[0];
        Assert.That(card.CreatedById, Is.EqualTo(_db.BoardMemberId));
        Assert.That(card.Labels.Single().Id, Is.EqualTo(label.Id));
        // The outsider was assigned in the original, but can't open the board.
        Assert.That(card.Assignees.Select(x => x.Id), Is.EqualTo(new[] { _db.BoardMemberId }));
        Assert.That(card.Subtasks.Single().Assignees.Select(x => x.Id), Is.EqualTo(new[] { _db.ProjectMemberId }));
        Assert.That(card.Reminders.Single().At, Is.GreaterThan(DateTime.Now), "the reminder already due is left out");
        Assert.That(card.RepeatInfo!.TargetColumnId, Is.EqualTo(columns[1].Id).And.Not.EqualTo(doneColumnId));
        Assert.That(card.Comments.OrderBy(x => x.Text).Select(x => (x.Text, x.CreatedById)), Is.EqualTo(new[]
        {
            ("", _db.BoardMemberId),
            ("Member's", _db.ProjectMemberId),
            ("Outsider's", _db.ProjectAdminId),
        }));

        // The comment's file is still the comment's, not one of the card's own.
        var sketch = card.Attachments.Single();
        Assert.That((sketch.OriginalName, sketch.CommentId), Is.EqualTo(("sketch.png", (int?)card.Comments.Single(x => x.Text == "").Id)));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(FilesPath, sketch.FileName)), Is.EqualTo("sketch"));
        Assert.That(cards[1].Attachments.Single().CommentId, Is.Null);

        var timer = card.TimeRecords.Single();
        Assert.That(timer.UserId, Is.EqualTo(_db.BoardAdminId));
        Assert.That(timer.EndedAt, Is.Not.Null, "a running timer stops at the time of the export");

        Assert.That(card.Activities, Has.Count.EqualTo(4), "the old HTML-only activity is left out");
        Assert.That(card.Activities.All(x => x.LegacyText is null), Is.True);

        var moved = card.Activities.OfType<CardMovedActivity>().Single();
        Assert.That((moved.FromColumnId, moved.ToColumnId), Is.EqualTo((columns[0].Id, columns[1].Id)));
        Assert.That(card.Activities.OfType<LabelAddedActivity>().Single().LabelId, Is.EqualTo(label.Id));
        Assert.That(card.Activities.OfType<LinkAddedActivity>().Single().RelatedCardId, Is.EqualTo(cards[1].Id));

        var joined = card.Activities.OfType<AssigneeAddedActivity>().Single();
        Assert.That((joined.UserId, joined.AssigneeId, joined.IsSelf), Is.EqualTo((_db.BoardMemberId, (int?)_db.BoardMemberId, true)));

        Assert.That(card.LinkedIssuesOne.Select(x => (x.CardTwoId, x.Category)), Is.EqualTo(new[] { (cards[1].Id, "blocks") }));
        Assert.That(cards[1].LinkedIssuesOne.Select(x => (x.CardTwoId, x.Category)), Is.EqualTo(new[] { (card.Id, "is blocked by") }));

        var attachment = cards[1].Attachments.Single();
        Assert.That(attachment.OriginalName, Is.EqualTo("report.pdf"));
        Assert.That(attachment.FileName, Is.Not.EqualTo(await StoredFileNameAsync()));
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(FilesPath, attachment.FileName)), Is.EqualTo(AttachmentBytes));
    }

    [Test]
    public async Task Import_WithoutMembers_GivesEverythingToTheImporter()
    {
        await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Full);

        var result = await _import.ImportAsync(file, _db.ProjectAdminId, new() { Name = " Restored " });

        var project = await LoadAsync(result.Value!.ProjectId);
        Assert.That(project.Name, Is.EqualTo("Restored"));
        Assert.That(project.Memberships.Select(x => (x.UserId, x.IsAdmin)), Is.EqualTo(new[] { (_db.ProjectAdminId, true) }));

        var board = project.Boards.Single();
        Assert.That(board.Memberships, Is.Empty);

        var cards = board.Columns.SelectMany(x => x.Cards).ToList();
        Assert.That(cards.Select(x => x.CreatedById).Distinct(), Is.EqualTo(new[] { _db.ProjectAdminId }));
        Assert.That(cards.SelectMany(x => x.Assignees), Is.Empty);
        Assert.That(cards.SelectMany(x => x.Subtasks).SelectMany(x => x.Assignees), Is.Empty);
        Assert.That(cards.SelectMany(x => x.Comments).Select(x => x.CreatedById).Distinct(), Is.EqualTo(new[] { _db.ProjectAdminId }));
        Assert.That(cards.SelectMany(x => x.TimeRecords).Select(x => x.UserId).Distinct(), Is.EqualTo(new[] { _db.ProjectAdminId }));
        Assert.That(cards.SelectMany(x => x.Activities).Select(x => x.UserId).Distinct(), Is.EqualTo(new[] { _db.ProjectAdminId }));
        Assert.That(cards.SelectMany(x => x.Activities).OfType<AssigneeAddedActivity>().Single().AssigneeId, Is.Null);
    }

    [Test]
    public async Task Import_MembersWithoutAccount_AreNoted()
    {
        await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Full);

        using (var db = _db.CreateDbContext())
        {
            await db.Users.Where(x => x.Id == _db.BoardAdminId).ExecuteUpdateAsync(x => x.SetProperty(u => u.NormalizedEmail, "MOVED@TEST"));
        }

        var result = await _import.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });

        Assert.That(result.Value!.Notes, Is.EqualTo(new[] { "1 member in the file has no account here with their e-mail address, so they weren't added." }));
        var project = await LoadAsync(result.Value.ProjectId);
        Assert.That(project.Boards.Single().Memberships.Select(x => x.UserId), Is.EqualTo(new[] { _db.BoardMemberId }));
    }

    [Test]
    public async Task Import_Template_CreatesTheBoardsWithoutCards()
    {
        await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Template);

        // Anyone can, like creating a project.
        var result = await _import.ImportAsync(file, _db.OutsiderId, new() { AddMembers = true });

        var project = await LoadAsync(result.Value!.ProjectId);
        Assert.That(project.Memberships.Select(x => (x.UserId, x.IsAdmin)), Is.EqualTo(new[] { (_db.OutsiderId, true) }));

        var board = project.Boards.Single();
        Assert.That(board.Labels.Select(x => x.Name), Is.EqualTo(new[] { "Bug" }));
        Assert.That(board.Columns.OrderBy(x => x.Index).Select(x => x.Name), Is.EqualTo(new[] { "To do", "Done" }));
        Assert.That(board.Columns.SelectMany(x => x.Cards), Is.Empty);
        Assert.That(file.Members, Is.Empty);
    }

    [Test]
    public async Task Import_SameFileTwice_ImportsTheSameProjectTwice()
    {
        await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Full);

        await _import.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });
        var second = await _import.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });

        var card = (await LoadAsync(second.Value!.ProjectId)).Boards.Single().Columns.SelectMany(x => x.Cards).Single(x => x.Number == 1);
        Assert.That(card.Activities.OfType<CardMovedActivity>().Single().FromColumnId, Is.EqualTo(card.ColumnId));
        Assert.That(card.Activities.Select(x => x.UserId), Does.Contain(_db.BoardMemberId));
    }

    /// <summary>
    /// What the app's forms refuse but is there all the same: Trello's labels can have no name, and neither can
    /// anything else its import takes over; repeats can be of a type that's unknown by now.
    /// </summary>
    [Test]
    public async Task Import_BackupOfOddData_StillWorks()
    {
        using (var db = _db.CreateDbContext())
        {
            db.Labels.Add(new Label { Name = "", BoardId = _db.BoardId, TextColor = Color.White, BackgroundColor = Color.Red });
            (await db.Columns.SingleAsync(x => x.Id == _db.ColumnId)).Name = "";
            (await db.Boards.SingleAsync(x => x.Id == _db.BoardId)).Name = "";

            var card = await db.Cards.SingleAsync(x => x.Id == _db.CardIds[0]);
            card.Name = "";
            card.Subtasks.Add(new Subtask { Text = "", Index = 0, CardId = card.Id });
            card.RepeatInfo = new RepeatInfo { Type = (RepeatType)77, Time = new TimeOnly(9, 0), CardPlacement = CardPlacement.Top };
            await db.SaveChangesAsync();
        }

        using var file = await ExportAndReadAsync(ProjectExportKind.Full);
        var result = await _import.ImportAsync(file, _db.ProjectAdminId, new() { AddMembers = true });
        Assert.That(result.Succeeded, Is.True, result.Message);

        var board = (await LoadAsync(result.Value!.ProjectId)).Boards.Single();
        var restored = board.Columns.Single().Cards.Single(x => x.Number == 1);
        Assert.That(board.Labels.Single().Name, Is.Empty);
        Assert.That(restored.Subtasks, Has.Count.EqualTo(1));
        Assert.That(restored.RepeatInfo, Is.Null, "nothing can run it");
    }

    [Test]
    public async Task Export_ThatCouldntBeImported_Refused()
    {
        using (var db = _db.CreateDbContext())
        {
            await db.Boards.Where(x => x.Id == _db.BoardId).ExecuteUpdateAsync(x => x.SetProperty(b => b.Code, "lower"));
        }

        foreach (var kind in Enum.GetValues<ProjectExportKind>())
        {
            var result = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, kind);
            Assert.That(result.Status, Is.EqualTo(OperationStatus.Conflict));
            Assert.That(result.Message, Does.Contain("1 to 5 upper-case letters"));
        }
    }

    [Test]
    public async Task Import_BackupAsJsonOnly_LeavesOutTheAttachments()
    {
        await SeedAsync();
        var export = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full);
        using var archive = new ZipArchive(export.Value!.Content, ZipArchiveMode.Read);
        await using var json = archive.GetEntry("project.json")!.Open();

        using var file = (await ProjectImportFile.ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.ProjectAdminId, new());

        Assert.That(file.HasFiles, Is.False);
        // The comment that was only a file has nothing left.
        var card = (await LoadAsync(result.Value!.ProjectId)).Boards.Single().Columns.SelectMany(x => x.Cards).Single(x => x.Number == 1);
        Assert.That(card.Comments.Select(x => x.Text), Is.EquivalentTo(new[] { "Member's", "Outsider's" }));
        Assert.That(result.Value!.Notes, Is.EqualTo(new[] { "Only a backup's ZIP archive has the attachments' files, so the 2 attachments in this file were left out." }));
    }

    #endregion

    #region Untrusted files

    [Test]
    public async Task Import_CantPutAnythingInTheNameOfSomeoneItDoesntMakeAMember()
    {
        // The project member is named as author everywhere, but isn't one of the file's members.
        var json = $$"""
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Evil",
              "people": [{ "id": 1, "displayName": "Victim", "email": "project@test" }],
              "boards": [{ "name": "B", "code": "EVL", "columns": [{ "id": 1, "name": "C", "cards": [{
                "id": 1, "name": "Card", "createdById": 1, "assigneeIds": [1],
                "comments": [{ "text": "I quit", "authorId": 1 }],
                "timeRecords": [{ "userId": 1, "startedAt": "2026-01-01T10:00:00", "endedAt": "2026-01-01T11:00:00" }],
                "activities": [{
                  "kind": "CommentPosted", "userId": 1, "id": 77, "cardId": {{_db.CardIds[0]}},
                  "legacyText": "<img src=x onerror=alert(1)>",
                  "user": { "id": 99, "userName": "intruder", "displayName": "Intruder", "passwordHash": "x" }
                }]
              }]}]}]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new() { AddMembers = true });

        var project = await LoadAsync(result.Value!.ProjectId);
        Assert.That(project.Memberships.Select(x => x.UserId), Is.EqualTo(new[] { _db.OutsiderId }));

        var card = project.Boards.Single().Columns.Single().Cards.Single();
        Assert.That(card.CreatedById, Is.EqualTo(_db.OutsiderId));
        Assert.That(card.Assignees, Is.Empty);
        Assert.That(card.Comments.Single().CreatedById, Is.EqualTo(_db.OutsiderId));
        Assert.That(card.TimeRecords.Single().UserId, Is.EqualTo(_db.OutsiderId));

        var activity = card.Activities.Single();
        Assert.That(activity.UserId, Is.EqualTo(_db.OutsiderId));
        Assert.That(activity.LegacyText, Is.Null);
        Assert.That(activity.Id, Is.Not.EqualTo(77));

        using var db = _db.CreateDbContext();
        Assert.That(await db.Users.AnyAsync(x => x.UserName == "intruder"), Is.False);
        Assert.That(await db.Activities.CountAsync(x => x.CardId == _db.CardIds[0]), Is.Zero);
    }

    [Test]
    public async Task Import_ArchiveFileUsedTwice_IsUnpackedOnce()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Twice",
              "boards": [{ "name": "B", "code": "TWO", "columns": [{ "name": "C", "cards": [
                { "name": "One", "attachments": [{ "name": "a.txt", "file": "attachments/1.txt" }] },
                { "name": "Two", "attachments": [{ "name": "b.txt", "file": "attachments/1.txt" }, { "name": "c.txt", "file": "../../secret.txt" }] }
              ]}]}]
            }
            """;

        using var file = (await ProjectImportFile.ReadAsync(Zip(("project.json", json), ("attachments/1.txt", "hello")))).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        var cards = (await LoadAsync(result.Value!.ProjectId)).Boards.Single().Columns.Single().Cards;
        Assert.That(cards.SelectMany(x => x.Attachments).Select(x => x.OriginalName), Is.EqualTo(new[] { "a.txt" }));
        Assert.That(result.Value.Notes, Is.EqualTo(new[] { "2 attachments had no file in the archive, so they were left out." }));
    }

    [Test]
    public async Task Import_NumbersMissingOrTaken_GetTheNextFreeOnes()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Numbers",
              "boards": [{ "name": "B", "code": "NUM", "columns": [{ "name": "C", "cards": [
                { "name": "A", "number": 5 }, { "name": "B", "number": 5 }, { "name": "C" }, { "name": "D", "number": 2 },
                { "name": "E", "number": 2147483647 }
              ]}]}]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        var cards = (await LoadAsync(result.Value!.ProjectId)).Boards.Single().Columns.Single().Cards.OrderBy(x => x.Index);
        Assert.That(cards.Select(x => (x.Name, x.Number)), Is.EqualTo(new[] { ("A", 5), ("B", 6), ("C", 7), ("D", 2), ("E", 8) }));
    }

    [Test]
    public async Task Import_PeopleWithoutId_AreNobody()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Zero",
              "people": [{ "id": 0, "displayName": "A", "email": "project@test" }, { "id": 0, "displayName": "B", "email": "board@test" }],
              "members": [{ "userId": 0 }],
              "boards": [{ "name": "B", "code": "ZER", "columns": [{ "name": "C", "cards": [{ "name": "K",
                "activities": [{ "kind": "CommentPosted" }]
              }]}]}]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new() { AddMembers = true });

        var project = await LoadAsync(result.Value!.ProjectId);
        Assert.That(project.Memberships.Select(x => x.UserId), Is.EqualTo(new[] { _db.OutsiderId }));
        Assert.That(project.Boards.Single().Columns.Single().Cards.Single().Activities.Single().UserId, Is.EqualTo(_db.OutsiderId));
    }

    /// <param name="stated">The size the archive's directory claims for a file that unpacks to 1000 bytes.</param>
    private async Task<OperationResult<ProjectImportService.ImportResult>> ImportWithStatedSizeAsync(int stated)
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Liar",
              "boards": [{ "name": "B", "code": "LIE", "columns": [{ "name": "C", "cards": [
                { "name": "K", "attachments": [{ "name": "a.txt", "file": "attachments/1.txt" }, { "name": "b.txt", "file": "attachments/2.txt" }] }
              ]}]}]
            }
            """;

        var bytes = Zip(("project.json", json), ("attachments/1.txt", "fine"), ("attachments/2.txt", new string('x', 1000))).ToArray();
        var directoryEntry = bytes.AsSpan().LastIndexOf("attachments/2.txt"u8) - 46;
        BitConverter.TryWriteBytes(bytes.AsSpan(directoryEntry + 24), stated);

        using var file = (await ProjectImportFile.ReadAsync(new MemoryStream(bytes))).Value!;
        return await _import.ImportAsync(file, _db.OutsiderId, new());
    }

    [Test]
    public async Task Import_FileShorterThanItSays_FailsAndLeavesNothing()
    {
        var result = await ImportWithStatedSizeAsync(5000);

        Assert.That(result.Message, Is.EqualTo("The archive is damaged."));
        Assert.That(Directory.GetFiles(FilesPath), Is.EquivalentTo(_existingFiles));
        using var db = _db.CreateDbContext();
        Assert.That(await db.Projects.AnyAsync(x => x.Name == "Liar"), Is.False);
    }

    [Test]
    public async Task Import_FileLongerThanItSays_FailsAndLeavesNothing()
    {
        var result = await ImportWithStatedSizeAsync(5);

        Assert.That(result.Message, Is.EqualTo("The archive is damaged."));
        Assert.That(Directory.GetFiles(FilesPath), Is.EquivalentTo(_existingFiles));
    }

    [TestCase("attachments/")]
    [TestCase("project.json")]
    public async Task DamagedByte_IsNoticed(string where)
    {
        await SeedAsync();
        var export = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full);
        using var copy = new MemoryStream();
        await using (var content = export.Value!.Content)
            await content.CopyToAsync(copy);

        // Packed again uncompressed, so the byte changed is one of the text and nothing but the checksum tells.
        var stored = new MemoryStream();
        using (var source = new ZipArchive(copy, ZipArchiveMode.Read))
        using (var target = new ZipArchive(stored, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var from = entry.Open();
                using var to = target.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
                from.CopyTo(to);
            }
        }

        var bytes = stored.ToArray();
        var at = bytes.AsSpan().IndexOf(where == "project.json" ? "Outsider"u8 : "the report"u8);
        Assert.That(at, Is.Positive);
        bytes[at] ^= 1;

        var read = await ProjectImportFile.ReadAsync(new MemoryStream(bytes));

        if (where == "project.json")
        {
            Assert.That(read.Message, Is.EqualTo("The archive is damaged."));
            return;
        }

        using var file = read.Value!;
        Assert.That((await _import.ImportAsync(file, _db.ProjectAdminId, new())).Message, Is.EqualTo("The archive is damaged."));
    }

    [Test]
    public async Task Import_UnpacksToFarMoreThanTheArchive_Refused()
    {
        // 8 files of 15 MB of zeros pack into a few hundred KB.
        var attachments = string.Join(",", Enumerable.Range(1, 8).Select(x => $$"""{ "name": "{{x}}.bin", "file": "attachments/{{x}}" }"""));
        var json = $$"""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "Bomb", "boards": [{ "name": "B", "code": "BOM", "columns": [{ "name": "C", "cards": [{ "name": "K", "attachments": [{{attachments}}] }] }] }] }""";
        var zeros = new string('0', (int)AppConstants.Limits.MAX_FILE_SIZE);

        using var file = (await ProjectImportFile.ReadAsync(Zip([("project.json", json), .. Enumerable.Range(1, 8).Select(x => ($"attachments/{x}", zeros))]))).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        Assert.That(result.Message, Does.Contain("far more than its size"));
        Assert.That(Directory.GetFiles(FilesPath), Is.EquivalentTo(_existingFiles));
    }

    [Test]
    public async Task Export_TooLargeToImportAgain_Refused()
    {
        await SeedAsync();
        var export = new ProjectExportService(_db.Factory, NullLogger<ProjectExportService>.Instance) { MaxManifestSize = 500 };

        foreach (var kind in Enum.GetValues<ProjectExportKind>())
        {
            var result = await export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, kind);
            Assert.That(result.Status, Is.EqualTo(OperationStatus.Conflict), kind.ToString());
        }
    }

    [Test]
    public async Task Read_LeavesNoTemporaryFileBehind()
    {
        Directory.CreateDirectory(StagedUploads.FolderPath);
        var before = Directory.GetFiles(StagedUploads.FolderPath);

        await ReadAsync("nonsense");
        await ProjectImportFile.ReadAsync(Zip(("other.txt", "x")));
        (await ReadAsync("""{ "format": "ticky-project", "version": 1, "kind": "Template", "name": "X" }""")).Value!.Dispose();

        Assert.That(Directory.GetFiles(StagedUploads.FolderPath), Is.EquivalentTo(before));
    }

    [Test]
    public async Task Times_AreServerTimeLikeInTheApi()
    {
        using var file = (await ReadAsync("""{ "format": "ticky-project", "version": 1, "kind": "Template", "name": "X", "exportedAt": "2026-06-01T12:00:00Z" }""")).Value!;

        using var opened = await file.OpenAsync();

        Assert.That(opened.Content.ExportedAt, Is.EqualTo(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc).ToLocalTime()));
    }

    [TestCase("not json at all", "isn't a Ticky project export")]
    [TestCase("""{ "format": "trello", "version": 1, "kind": "Full", "name": "X" }""", "isn't a Ticky project export")]
    // What Trello and others have under names the format uses too.
    [TestCase("""{ "name": "Board", "members": [{ "id": "m1", "fullName": "X" }], "lists": [], "cards": [], "labels": [] }""", "To import a Trello board")]
    [TestCase("""{ "format": { "a": 1 }, "version": "one" }""", "isn't a Ticky project export")]
    // A newer format may hold anything, and still has to be told apart.
    [TestCase("""{ "boards": { "something": "else" }, "version": 7, "format": "ticky-project" }""", "newer version of Ticky")]
    [TestCase("""{ "format": "ticky-project", "version": 2, "kind": "Full", "name": "X" }""", "newer version of Ticky")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [null] }""", "isn't a Ticky project export")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": null }""", "isn't a Ticky project export")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "abc" }] }""", "1 to 5 upper-case letters")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB\n" }] }""", "1 to 5 upper-case letters")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "labels": [{ "name": "L", "textColor": "#FFFFFF\n", "backgroundColor": "#FFFFFF" }] }] }""", "must be like #DC2626")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "columns": [{ "id": 3, "name": "C" }, { "id": 3, "name": "D" }] }] }""", "Two columns in the file have the id 3")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "archiveDoneCardsAfterDays": -1 }] }""", "or 0 to never archive")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "archiveDoneCardsAfterDays": 3651 }] }""", "or 0 to never archive")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "labels": [{ "name": "L", "textColor": "red", "backgroundColor": "#FFFFFF" }] }] }""", "must be like #DC2626")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "columns": [{ "name": "C", "cards": [{ "name": "K", "priority": 99 }] }] }] }""", "isn't a Ticky project export")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "columns": [{ "name": "C", "cards": [{ "name": "K", "activities": [{ "kind": "Hacked", "userId": 1 }] }] }] }] }""", "isn't a Ticky project export")]
    [TestCase("""{ "format": "ticky-project", "version": 1, "kind": "Full", "name": "X", "boards": [{ "name": "B", "code": "AB", "columns": [{ "name": "C", "cards": [{ "name": "K", "activities": [{ "kind": "RepeatSet", "repeatType": "Daily, WeekDays" }] }] }] }] }""", "Ticky")]
    public async Task Read_NotAnImportableExport_Invalid(string json, string message)
    {
        var result = await ReadAsync(json);

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(result.Message, Does.Contain(message));
    }

    [Test]
    public async Task Read_ArchiveWithoutTheProject_Invalid()
    {
        var result = await ProjectImportFile.ReadAsync(Zip(("attachments/1.txt", "hello")));

        Assert.That(result.Message, Does.Contain("has no project.json"));
    }

    [Test]
    public async Task Read_DamagedArchive_Invalid()
    {
        var result = await ProjectImportFile.ReadAsync(new MemoryStream("PK not really an archive"u8.ToArray()));

        Assert.That(result.Message, Is.EqualTo("The archive is damaged."));
    }

    [Test]
    public async Task OneAtATime_OthersWaitForTheirTurn()
    {
        await SeedAsync();
        using var file = await ExportAndReadAsync(ProjectExportKind.Full);
        using var pass = await ProjectTransferGate.EnterAsync();

        var export = _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full);
        var import = _import.ImportAsync(file, _db.ProjectAdminId, new());
        var read = ReadAsync("""{ "format": "ticky-project", "version": 1, "kind": "Template", "name": "X" }""");
        await Task.Delay(300);
        Assert.That(export.IsCompleted || import.IsCompleted || read.IsCompleted, Is.False);
        Assert.That(await ProjectTransferGate.EnterAsync(maxWait: TimeSpan.Zero), Is.Null, "gives up after the wait");

        pass!.Dispose();
        pass.Dispose();

        Assert.That((await export).Succeeded && (await import).Succeeded && (await read).Succeeded, Is.True);
        (await export).Value!.Content.Dispose();
        (await read).Value!.Dispose();

        using var again = await ProjectTransferGate.EnterAsync(maxWait: TimeSpan.Zero);
        Assert.That(again, Is.Not.Null, "everyone left");
        Assert.That(await ProjectTransferGate.EnterAsync(maxWait: TimeSpan.Zero), Is.Null, "leaving twice lets in only one");
    }

    [Test]
    public async Task Export_WithTooManyFilesToImportAgain_Refused()
    {
        await SeedAsync();
        var export = new ProjectExportService(_db.Factory, NullLogger<ProjectExportService>.Instance) { MaxFileListSize = 100 };

        var result = await export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full);

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Conflict));
        Assert.That(result.Message, Does.Contain("too many attachments"));
    }

    [Test]
    public async Task Import_LinkWithOneSide_GetsBoth()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Links",
              "links": [{ "cardId": 1, "linkedCardId": 2, "category": "blocks" }, { "cardId": 2, "linkedCardId": 3, "category": "relates to" }, { "cardId": 3, "linkedCardId": 2, "category": "relates to" }],
              "boards": [{ "name": "B", "code": "LNK", "columns": [{ "name": "C", "cards": [{ "id": 1, "name": "A" }, { "id": 2, "name": "B" }, { "id": 3, "name": "C" }] }] }]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        var cards = (await LoadAsync(result.Value!.ProjectId)).Boards.Single().Columns.Single().Cards.OrderBy(x => x.Index).ToList();
        Assert.That(
            cards.SelectMany(card => card.LinkedIssuesOne.Select(x => $"{card.Name} {x.Category} {cards.Single(c => c.Id == x.CardTwoId).Name}")),
            Is.EquivalentTo(new[] { "A blocks B", "B is blocked by A", "B relates to C", "C relates to B" })
        );
    }

    [Test]
    public async Task Import_ColumnFinishedAndNotReady_StaysFinished()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Template", "name": "Flags",
              "boards": [{ "name": "B", "code": "FLG", "columns": [
                { "name": "Both", "finished": true, "notReady": true },
                { "name": "Ideas", "notReady": true },
                { "name": "Done", "finished": true }
              ]}]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        var columns = (await LoadAsync(result.Value!.ProjectId)).Boards.Single().Columns.OrderBy(x => x.Index);
        Assert.That(
            columns.Select(x => (x.Name, x.Finished, x.NotReady)),
            Is.EqualTo(new[] { ("Both", true, false), ("Ideas", false, true), ("Done", true, false) })
        );
    }

    [Test]
    public async Task Import_RepeatIntoAnotherBoard_LosesTheTarget()
    {
        var json = """
            {
              "format": "ticky-project", "version": 1, "kind": "Full", "name": "Repeats",
              "boards": [
                { "name": "One", "code": "ONE", "columns": [{ "id": 1, "name": "C", "cards": [
                  { "name": "Own", "repeat": { "type": "Daily", "time": "09:00:00", "cardPlacement": "Top", "targetColumnId": 1 } },
                  { "name": "Other", "repeat": { "type": "Daily", "time": "09:00:00", "cardPlacement": "Top", "targetColumnId": 2 } }
                ]}]},
                { "name": "Two", "code": "TWO", "columns": [{ "id": 2, "name": "D" }] }
              ]
            }
            """;

        using var file = (await ReadAsync(json)).Value!;
        var result = await _import.ImportAsync(file, _db.OutsiderId, new());

        var column = (await LoadAsync(result.Value!.ProjectId)).Boards.Single(x => x.Code == "ONE").Columns.Single();
        Assert.That(column.Cards.Single(x => x.Name == "Own").RepeatInfo!.TargetColumnId, Is.EqualTo(column.Id));
        Assert.That(column.Cards.Single(x => x.Name == "Other").RepeatInfo!.TargetColumnId, Is.Null);
    }

    [Test]
    public async Task Failures_LetTheNextOneIn()
    {
        await ReadAsync("nonsense");
        await ProjectImportFile.ReadAsync(new MemoryStream("PK not an archive"u8.ToArray()));
        await _export.ExportAsync(_db.ProjectId, _db.OutsiderId, ProjectExportKind.Full);
        await ImportWithStatedSizeAsync(5);

        using var pass = await ProjectTransferGate.EnterAsync(maxWait: TimeSpan.Zero);
        Assert.That(pass, Is.Not.Null);
    }

    [Test]
    public async Task Waiting_CanBeCancelled()
    {
        using var pass = await ProjectTransferGate.EnterAsync();
        using var cancel = new CancellationTokenSource();
        var export = _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, ProjectExportKind.Full, cancel.Token);
        await cancel.CancelAsync();

        Assert.That(async () => await export, Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public async Task Read_ArchiveWithTooManyFiles_Refused()
    {
        // Long names, so the list is over the limit with few files. Its end claims there's only one.
        var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < 300; i++)
                archive.CreateEntry(i + new string('x', 60_000));
        }

        var bytes = stream.ToArray();
        var result = await ProjectImportFile.ReadAsync(new MemoryStream(bytes));
        Assert.That(result.Message, Is.EqualTo("The archive has too many files."));

        bytes[^14] = bytes[^12] = 1;
        bytes[^13] = bytes[^11] = 0;
        Assert.That((await ProjectImportFile.ReadAsync(new MemoryStream(bytes))).Succeeded, Is.False);
    }

    /// <summary>
    /// Ids in an imported activity point at whatever has that id here, so the import must point each of them at the
    /// imported thing or at nothing. This lists the ones it handles: a new kind of activity with another id has to be
    /// handled there too.
    /// </summary>
    [Test]
    public void EveryIdAnActivityCanHold_IsHandledByTheImport()
    {
        var handled = new[] { "FromColumnId", "ToColumnId", "AssigneeId", "LabelId", "RelatedCardId" };

        var ids = DataContext.ActivityClasses
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(x => x.DeclaringType != typeof(Activity) && x.DeclaringType != typeof(AbstractDbEntity) && x.CanWrite)
            .Where(x => (Nullable.GetUnderlyingType(x.PropertyType) ?? x.PropertyType) == typeof(int))
            .Select(x => x.Name)
            .Distinct();

        Assert.That(ids, Is.SubsetOf(handled));
    }

    #endregion

    /// <summary>
    /// Fills the test board: a "Done" column and a label; card 1 with that label, assignees, a subtask, reminders, a
    /// repeat, comments, a running timer, activities and a link to card 2; card 2 with an attachment.
    /// </summary>
    /// <returns>The id of the "Done" column.</returns>
    private async Task<int> SeedAsync()
    {
        using var db = _db.CreateDbContext();

        var done = new Column { Name = "Done", BoardId = _db.BoardId, Index = 1, Finished = true };
        var bug = new Label { Name = "Bug", BoardId = _db.BoardId, TextColor = Color.White, BackgroundColor = Color.FromArgb(220, 38, 38) };
        db.AddRange(done, bug);
        await db.SaveChangesAsync();

        var users = await db.Users.ToDictionaryAsync(x => x.Id);
        var card = await db.Cards.SingleAsync(x => x.Id == _db.CardIds[0]);

        card.Labels.Add(bug);
        card.Assignees.AddRange([users[_db.BoardMemberId], users[_db.OutsiderId]]);
        card.Subtasks.Add(new Subtask { Text = "Check", Index = 0, CardId = card.Id, Assignees = { users[_db.ProjectMemberId] } });
        card.Reminders.Add(new Reminder { At = DateTime.Now.AddDays(2), CardId = card.Id });
        card.Reminders.Add(new Reminder { At = DateTime.Now.AddDays(-2), CardId = card.Id });
        card.RepeatInfo = new RepeatInfo { Type = RepeatType.Daily, Time = new TimeOnly(9, 0), CardPlacement = CardPlacement.Top, TargetColumnId = done.Id };
        card.Comments.Add(new Comment { Text = "Member's", CreatedById = _db.ProjectMemberId, CardId = card.Id });
        card.Comments.Add(new Comment { Text = "Outsider's", CreatedById = _db.OutsiderId, CardId = card.Id });
        card.TimeRecords.Add(new TimeRecord { UserId = _db.BoardAdminId, CardId = card.Id, StartedAt = DateTime.Now.AddHours(-1) });
        card.Activities.AddRange(
        [
            new CardMovedActivity { UserId = _db.BoardMemberId, FromColumnId = _db.ColumnId, FromColumnName = "To do", ToColumnId = done.Id, ToColumnName = "Done", ToColumnFinished = true },
            new LabelAddedActivity { UserId = _db.BoardAdminId, LabelId = bug.Id, LabelName = "Bug" },
            new LinkAddedActivity { UserId = _db.BoardMemberId, RelatedCardId = _db.CardIds[1], RelatedCardCode = "TST-2", Category = "blocks" },
            new AssigneeAddedActivity { UserId = _db.BoardMemberId, AssigneeId = _db.BoardMemberId, AssigneeName = "Board member" },
            new GenericActivity { UserId = _db.BoardMemberId, LegacyText = "<b>old</b>" },
        ]);

        db.CardLinks.AddRange(
            new CardLink { CardOneId = _db.CardIds[0], CardTwoId = _db.CardIds[1], Category = "blocks" },
            new CardLink { CardOneId = _db.CardIds[1], CardTwoId = _db.CardIds[0], Category = "is blocked by" });

        // A file posted with a comment that has no text.
        var sketchName = UploadHelper.CreateStoredFileName(FilesPath, "sketch.png");
        await File.WriteAllTextAsync(Path.Combine(FilesPath, sketchName), "sketch");
        card.Comments.Add(new Comment
        {
            Text = "",
            CreatedById = _db.BoardMemberId,
            CardId = card.Id,
            Attachments = { new Attachment { CardId = card.Id, FileName = sketchName, OriginalName = "sketch.png" } },
        });

        var storedName = UploadHelper.CreateStoredFileName(FilesPath, "report.pdf");
        await File.WriteAllBytesAsync(Path.Combine(FilesPath, storedName), AttachmentBytes);
        db.Attachments.Add(new Attachment { CardId = _db.CardIds[1], FileName = storedName, OriginalName = "report.pdf" });

        await db.SaveChangesAsync();
        return done.Id;
    }

    private async Task<int> AttachmentIdAsync(string originalName)
    {
        using var db = _db.CreateDbContext();
        return await db.Attachments.Where(x => x.OriginalName == originalName).Select(x => x.Id).SingleAsync();
    }

    private async Task<string> StoredFileNameAsync()
    {
        using var db = _db.CreateDbContext();
        return await db.Attachments.Where(x => x.CardId == _db.CardIds[1]).Select(x => x.FileName).SingleAsync();
    }

    private async Task<ProjectImportFile> ExportAndReadAsync(ProjectExportKind kind)
    {
        var export = await _export.ExportAsync(_db.ProjectId, _db.ProjectAdminId, kind);
        Assert.That(export.Succeeded, Is.True, export.Message);

        await using var content = export.Value!.Content;
        var read = await ProjectImportFile.ReadAsync(content);
        Assert.That(read.Succeeded, Is.True, read.Message);

        return read.Value!;
    }

    private static Task<OperationResult<ProjectImportFile>> ReadAsync(string json) =>
        ProjectImportFile.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    private static MemoryStream Zip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private async Task<Project> LoadAsync(int projectId)
    {
        using var db = _db.CreateDbContext();

        return await db.Projects
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.Memberships)
            .Include(x => x.Boards).ThenInclude(x => x.Memberships)
            .Include(x => x.Boards).ThenInclude(x => x.Labels)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Labels)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Assignees)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Subtasks).ThenInclude(x => x.Assignees)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Reminders)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Comments)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.TimeRecords)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Activities)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Attachments)
            .Include(x => x.Boards).ThenInclude(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.LinkedIssuesOne)
            .SingleAsync(x => x.Id == projectId);
    }
}
