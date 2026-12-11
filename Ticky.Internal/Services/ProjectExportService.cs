using System.Data;
using System.IO.Compression;
using Ticky.Base.DTOs.ProjectExport;

namespace Ticky.Internal.Services;

/// <summary>
/// Exports a project for <see cref="ProjectImportService"/> to import here or on another Ticky: as a template (its
/// boards' columns and labels, without cards or people, safe to share) or as a full backup (everything, in a ZIP
/// archive with the attachments' files). Only the project's admins may export it, since a backup holds the members'
/// e-mail addresses.
/// </summary>
public class ProjectExportService(IDbContextFactory<DataContext> dbContextFactory, ILogger<ProjectExportService> logger)
{
    public const string JSON_CONTENT_TYPE = "application/json";
    public const string ZIP_CONTENT_TYPE = "application/zip";

    /// <summary>
    /// The largest project description to export, not counting attachments: what an import reads, so there is never a
    /// backup that can't be restored. Lower in tests.
    /// </summary>
    public long MaxManifestSize { get; init; } = Constants.ProjectExport.MAX_MANIFEST_SIZE;

    /// <summary>The largest list of files in a backup's archive, like <see cref="MaxManifestSize"/>. Lower in tests.</summary>
    public long MaxFileListSize { get; init; } = Constants.ProjectExport.MAX_FILE_LIST_SIZE;

    /// <summary>An export ready to download. Whoever gets it disposes <see cref="Content"/>.</summary>
    public sealed record ExportFile(string FileName, string ContentType, Stream Content);

    /// <param name="cancellationToken">Stops waiting for other exports and imports.</param>
    public async Task<OperationResult<ExportFile>> ExportAsync(int projectId, int userId, ProjectExportKind kind, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(kind))
            return OperationResult.Invalid("Type", "Export a template or a full backup.");

        if (await CheckAdminAsync(projectId, userId) is { } denied)
            return denied;

        var manifest = UploadHelper.CreateTempFile();
        var keep = false;

        try
        {
            var described = await DescribeAsync(projectId, userId, kind, manifest, cancellationToken);

            if (!described.Succeeded)
                return new OperationResult(described.Status, described.Message, described.Field);

            var (projectName, files) = described.Value!;
            var fileName = FileName(projectName, kind, DateTime.Now);
            manifest.Position = 0;

            if (kind == ProjectExportKind.Template)
            {
                keep = true;
                return new ExportFile(fileName, JSON_CONTENT_TYPE, manifest);
            }

            var archive = await WriteArchiveAsync(manifest, files);

            if (archive is null)
                return OperationResult.Conflict("The project has too many attachments to be imported again. Split it into smaller projects first.");

            return new ExportFile(fileName, ZIP_CONTENT_TYPE, archive);
        }
        finally
        {
            if (!keep)
                await manifest.DisposeAsync();
        }
    }

    /// <summary>What an export is made of, besides the description of the project.</summary>
    private sealed record Described(string ProjectName, List<(string Entry, string Path)> Files);

    /// <summary>Writes the project's description. It's the part that holds the whole project, so one runs at a time.</summary>
    private async Task<OperationResult<Described>> DescribeAsync(int projectId, int userId, ProjectExportKind kind, Stream manifest, CancellationToken cancellationToken)
    {
        using var pass = await ProjectTransferGate.EnterAsync(cancellationToken);

        if (pass is null)
            return ProjectTransferGate.Busy;

        // The role may have been taken away while waiting.
        if (await CheckAdminAsync(projectId, userId) is { } denied)
            return denied;

        using var db = dbContextFactory.CreateDbContext();

        // It's read in many queries; this way they all see the same moment, whatever people change meanwhile.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var project = await LoadAsync(db, projectId, kind);

        if (project is null)
            return OperationResult.NotFound(BoardAccessHelper.PROJECT_NOT_FOUND);

        var files = new List<(string Entry, string Path)>();
        var export = kind == ProjectExportKind.Template ? ToTemplate(project) : await ToBackupAsync(db, project, files);

        if (ProjectExportValidator.Check(export) is { } problem)
            return OperationResult.Conflict($"The project couldn't be imported again, so fix this first: {problem}");

        await ProjectExportSerializer.SerializeAsync(manifest, export);

        if (manifest.Length > MaxManifestSize)
            return OperationResult.Conflict($"The project is larger than {MaxManifestSize.ToHumanReadableSize()}, not counting attachments, so it couldn't be imported again. Split it into smaller projects first.");

        return new Described(project.Name, files);
    }

    private async Task<OperationResult?> CheckAdminAsync(int projectId, int userId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return await db.CheckProjectAdminAsync(projectId, userId, "export the project");
    }

    /// <summary>The download's name, like <c>Website-backup-2026-11-28.zip</c>.</summary>
    public static string FileName(string projectName, ProjectExportKind kind, DateTime at)
    {
        var name = new string(projectName.Trim().Select(x => char.IsLetterOrDigit(x) || x is '-' or '_' or ' ' ? x : '_').ToArray()).Trim();

        if (name.Length == 0)
            name = "project";

        return kind == ProjectExportKind.Template
            ? $"{name}-template.json"
            : $"{name}-backup-{at:yyyy-MM-dd}.zip";
    }

    private static async Task<Project?> LoadAsync(DataContext db, int projectId, ProjectExportKind kind)
    {
        var query = db.Projects
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.Boards)
                .ThenInclude(x => x.Labels)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns);

        if (kind == ProjectExportKind.Template)
            return await query.FirstOrDefaultAsync(x => x.Id == projectId);

        return await query
            .Include(x => x.Memberships)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Memberships)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Labels)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Assignees)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Subtasks)
                            .ThenInclude(x => x.Assignees)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Reminders)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Comments)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Attachments)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.TimeRecords)
            .Include(x => x.Boards)
                .ThenInclude(x => x.Columns)
                    .ThenInclude(x => x.Cards)
                        .ThenInclude(x => x.Activities)
            .FirstOrDefaultAsync(x => x.Id == projectId);
    }

    private static ProjectExportDTO ToTemplate(Project project) =>
        new()
        {
            Format = Constants.ProjectExport.FORMAT,
            Version = Constants.ProjectExport.VERSION,
            Kind = ProjectExportKind.Template,
            ExportedAt = DateTime.Now,
            Name = project.Name,
            Boards = Boards(project).Select(ToDto).ToList(),
        };

    /// <param name="files">Gets the attachments' files to pack, by their place in the archive.</param>
    private async Task<ProjectExportDTO> ToBackupAsync(DataContext db, Project project, List<(string Entry, string Path)> files)
    {
        var cards = Boards(project).SelectMany(x => x.Columns).SelectMany(x => x.Cards).ToList();

        // Each direction of a link is its own row, so both are here when both cards are in the project.
        var links = await db.CardLinks
            .AsNoTracking()
            .Where(x => x.CardOne.Column.Board.ProjectId == project.Id && x.CardTwo.Column.Board.ProjectId == project.Id)
            .OrderBy(x => x.Id)
            .Select(x => new ExportLinkDTO { CardId = x.CardOneId, LinkedCardId = x.CardTwoId, Category = x.Category })
            .ToListAsync();

        var people = await PeopleAsync(db, project, cards);

        return ToTemplate(project) with
        {
            Kind = ProjectExportKind.Full,
            People = people,
            Members = project.Memberships.OrderBy(x => x.AddedAt).Select(ToDto).ToList(),
            Boards = Boards(project).Select(board => ToDto(board) with
            {
                Members = board.Memberships.OrderBy(x => x.AddedAt).Select(ToDto).ToList(),
                Columns = Columns(board)
                    .Select(column => ToDto(column) with { Cards = column.Cards.OrderBy(x => x.Index).Select(card => ToDto(card, files)).ToList() })
                    .ToList(),
            }).ToList(),
            Links = links,
        };
    }

    private static IEnumerable<Board> Boards(Project project) => project.Boards.OrderBy(x => x.Id);

    private static IEnumerable<Column> Columns(Board board) => board.Columns.OrderBy(x => x.Index);

    /// <summary>Everyone the backup mentions, with only their name and e-mail address.</summary>
    private static async Task<List<ExportPersonDTO>> PeopleAsync(DataContext db, Project project, List<Card> cards)
    {
        var ids = project.Memberships.Select(x => x.UserId)
            .Concat(project.Boards.SelectMany(x => x.Memberships).Select(x => x.UserId))
            .Concat(cards.Select(x => x.CreatedById))
            .Concat(cards.SelectMany(x => x.Assignees).Select(x => x.Id))
            .Concat(cards.SelectMany(x => x.Subtasks).SelectMany(x => x.Assignees).Select(x => x.Id))
            .Concat(cards.SelectMany(x => x.Comments).Select(x => x.CreatedById))
            .Concat(cards.SelectMany(x => x.TimeRecords).Select(x => x.UserId))
            .Concat(cards.SelectMany(x => x.Activities).Select(x => x.UserId))
            .Concat(cards.SelectMany(x => x.Activities).Select(x => x switch
            {
                AssigneeActivity a => a.AssigneeId,
                SubtaskAssigneeActivity a => a.AssigneeId,
                _ => null,
            }).OfType<int>())
            .ToHashSet();

        return await db.Users
            .AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .OrderBy(x => x.Id)
            .Select(x => new ExportPersonDTO { Id = x.Id, DisplayName = x.DisplayName, Email = x.Email })
            .ToListAsync();
    }

    private static ExportMemberDTO ToDto(IMembership membership) =>
        new() { UserId = membership.UserId, IsAdmin = membership.IsAdmin, AddedAt = membership.AddedAt };

    /// <summary>The board's set-up, without cards or people.</summary>
    private static ExportBoardDTO ToDto(Board board) =>
        new()
        {
            Name = board.Name,
            Description = board.Description,
            Code = board.Code,
            DisableSortingAnimations = board.DisableSortingAnimations,
            ArchiveDoneCardsAfterDays = board.ArchiveDoneCardsAfterDays,
            Labels = board.Labels.OrderBy(x => x.Id).Select(ToDto).ToList(),
            Columns = Columns(board).Select(ToDto).ToList(),
        };

    private static ExportLabelDTO ToDto(Label label) =>
        new()
        {
            Id = label.Id,
            Name = label.Name,
            TextColor = label.TextColor.ToColorInputValue(),
            BackgroundColor = label.BackgroundColor.ToColorInputValue(),
        };

    /// <summary>The column, without its cards.</summary>
    private static ExportColumnDTO ToDto(Column column) =>
        new()
        {
            Id = column.Id,
            Name = column.Name,
            MaxCards = column.MaxCards,
            Finished = column.Finished,
            NotReady = column.NotReady,
            Collapsed = column.Collapsed,
            NewCardPlacement = column.NewCardPlacement,
        };

    private ExportCardDTO ToDto(Card card, List<(string Entry, string Path)> files) =>
        new()
        {
            Id = card.Id,
            Number = card.Number,
            Name = card.Name,
            Description = card.Description,
            Priority = card.Priority,
            Deadline = card.Deadline,
            DeadlineProcessed = card.DeadlineProcessed,
            Flagged = card.Flagged,
            SnoozedUntil = card.SnoozedUntil,
            ArchivedAt = card.ArchivedAt,
            CreatedById = card.CreatedById,
            CreatedAt = card.CreatedAt,
            LabelIds = card.Labels.Select(x => x.Id).Order().ToList(),
            AssigneeIds = card.Assignees.Select(x => x.Id).Order().ToList(),
            Subtasks = card.Subtasks.OrderBy(x => x.Index).Select(x => new ExportSubtaskDTO
            {
                Text = x.Text,
                Completed = x.Completed,
                AssigneeIds = x.Assignees.Select(user => user.Id).Order().ToList(),
            }).ToList(),
            Reminders = card.Reminders.Select(x => x.At).Order().ToList(),
            // One of an unknown type (old or hand-edited data) never runs, and has no name to write it by.
            Repeat = card.RepeatInfo is { } repeat && Enum.IsDefined(repeat.Type) && Enum.IsDefined(repeat.CardPlacement) ? repeat : null,
            Comments = card.Comments.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => new ExportCommentDTO
            {
                Text = x.Text,
                AuthorId = x.CreatedById,
                CreatedAt = x.CreatedAt,
                Attachments = ToDtos(card.Attachments.Where(a => a.CommentId == x.Id), files),
            }).ToList(),
            Attachments = ToDtos(card.Attachments.Where(x => x.CommentId is null), files),
            TimeRecords = card.TimeRecords.OrderBy(x => x.StartedAt).Select(x => new ExportTimeRecordDTO
            {
                UserId = x.UserId,
                StartedAt = x.StartedAt,
                EndedAt = x.EndedAt,
            }).ToList(),
            // Old activities whose text couldn't be converted are only that text, which is HTML: nothing to export.
            Activities = card.Activities.Where(x => x is not GenericActivity).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList(),
        };

    private List<ExportAttachmentDTO> ToDtos(IEnumerable<Attachment> attachments, List<(string Entry, string Path)> files) =>
        attachments.OrderBy(x => x.Id).Select(x => ToDto(x, files)).OfType<ExportAttachmentDTO>().ToList();

    /// <summary>The attachment, with its file queued in <paramref name="files"/>; null if the file is gone.</summary>
    private ExportAttachmentDTO? ToDto(Attachment attachment, List<(string Entry, string Path)> files)
    {
        var path = AttachmentService.PathOf(attachment);

        if (Path.GetFileName(attachment.FileName) != attachment.FileName || !File.Exists(path))
        {
            logger.LogWarning("The file of attachment {AttachmentId} is missing, so the export leaves it out.", attachment.Id);
            return null;
        }

        // Named by id, not by the uploaded name, which could mean a path to whatever unpacks the archive.
        var entry = $"{Constants.ProjectExport.ATTACHMENTS_FOLDER}{attachment.Id}{UploadHelper.GetSafeExtension(attachment.OriginalName)}";
        files.Add((entry, path));

        return new ExportAttachmentDTO { Name = attachment.OriginalName, File = entry, CreatedAt = attachment.CreatedAt };
    }

    /// <summary>
    /// The backup's ZIP archive, in a temporary file that's deleted once the stream is closed. Null if an import would
    /// refuse it for its number of files.
    /// </summary>
    private async Task<Stream?> WriteArchiveAsync(Stream manifest, List<(string Entry, string Path)> files)
    {
        var stream = UploadHelper.CreateTempFile();

        try
        {
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                await using (var entry = archive.CreateEntry(Constants.ProjectExport.MANIFEST_ENTRY, CompressionLevel.Optimal).Open())
                    await manifest.CopyToAsync(entry);

                foreach (var (name, path) in files)
                {
                    FileStream source;

                    try
                    {
                        source = File.OpenRead(path);
                    }
                    catch (FileNotFoundException)
                    {
                        // Deleted since the project was read. The rest is still worth having; importing notes the gap.
                        logger.LogWarning("The file {Path} was deleted while exporting, so the export leaves it out.", path);
                        continue;
                    }

                    // Mostly compressed already (images, PDFs, archives), so packing them again would only take time.
                    await using (source)
                    await using (var target = archive.CreateEntry(name, CompressionLevel.NoCompression).Open())
                        await source.CopyToAsync(target);
                }
            }

            // As an import opens it.
            using (ReadBudgetStream.OpenArchive(stream, MaxFileListSize)) { }

            stream.Position = 0;
            return stream;
        }
        catch (ReadBudgetStream.BudgetExceededException)
        {
            await stream.DisposeAsync();
            return null;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }
}
