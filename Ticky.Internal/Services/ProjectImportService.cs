using Ticky.Base.DTOs.ProjectExport;
using Ticky.Base.Entities.Owned;

namespace Ticky.Internal.Services;

/// <summary>
/// Imports a project export (see <see cref="ProjectExportService"/>) as a new project, with the importing user as its
/// admin. Anyone can, as anyone can create a project. Everything gets new ids, and a backup's attachments new files.
/// </summary>
/// <remarks>
/// People in a backup are found by their e-mail address. Only with <see cref="ImportOptions.AddMembers"/> do those with
/// an account here become members again, and only members keep what's theirs in the file: their assignments, and the
/// cards, comments, time records and history they made. Everything else anyone did becomes the importer's, and other
/// assignments are left out. So a file can't put anything in the name of someone it doesn't make a member, and whoever
/// it makes a member sees the project, as with adding them by e-mail address.
/// </remarks>
public class ProjectImportService(IDbContextFactory<DataContext> dbContextFactory, ILogger<ProjectImportService> logger)
{
    public sealed record ImportOptions
    {
        /// <summary>The new project's name; none for the one in the file.</summary>
        public string? Name { get; init; }

        /// <summary>
        /// Whether the file's members who have an account here become members of the new project and its boards again.
        /// </summary>
        public bool AddMembers { get; init; }
    }

    /// <param name="ProjectId">The new project's id.</param>
    /// <param name="Notes">What was left out and why, for people to read.</param>
    public sealed record ImportResult(int ProjectId, IReadOnlyList<string> Notes);

    /// <param name="cancellationToken">Stops waiting for other imports and exports, not the import once it has begun.</param>
    public async Task<OperationResult<ImportResult>> ImportAsync(ProjectImportFile file, int userId, ImportOptions options, CancellationToken cancellationToken = default)
    {
        var name = (string.IsNullOrWhiteSpace(options.Name) ? file.Name : options.Name).Trim();

        if (OperationResult.RequireText(name, nameof(Project.Name)) is { } empty)
            return empty;

        using var pass = await ProjectTransferGate.EnterAsync(cancellationToken);

        if (pass is null)
            return ProjectTransferGate.Busy;

        using var db = dbContextFactory.CreateDbContext();
        var importer = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);

        if (importer is null)
            return OperationResult.NotFound("Your account doesn't exist anymore.");

        using var opened = await file.OpenAsync();
        var import = new Import(db, file, opened, importer, options.AddMembers);

        try
        {
            await import.FindPeopleAsync();
            var project = await import.BuildAsync(name);

            await using var transaction = await db.Database.BeginTransactionAsync();

            db.Projects.Add(project);
            await db.SaveChangesAsync();

            // What points at things by id alone can only be set once they have their ids.
            import.SetIds();
            await db.SaveChangesAsync();

            // If committing fails, it may still have gone through, so the files stay. The cleanup job deletes them if not.
            import.KeepFiles();
            await transaction.CommitAsync();
            return new ImportResult(project.Id, import.Notes());
        }
        catch (VerifiedStream.LimitExceededException)
        {
            import.DeleteFiles();
            return OperationResult.Invalid("File", $"The archive's files unpack to more than they say they are, or to more than {file.MaxUnpackedSize.ToHumanReadableSize()} in all, far more than its size.");
        }
        catch (InvalidDataException)
        {
            import.DeleteFiles();
            return OperationResult.Invalid("File", "The archive is damaged.");
        }
        catch (DbUpdateException ex)
        {
            import.DeleteFiles();
            logger.LogWarning(ex, "The database refused an imported project.");
            return OperationResult.Invalid("File", "The database refused some of the file's values, like a date outside the years 1000 to 9999.");
        }
        catch
        {
            import.DeleteFiles();
            throw;
        }
    }

    /// <summary>One import: the new project as it's built, and how the file's ids map to what replaces them.</summary>
    private sealed class Import(DataContext db, ProjectImportFile file, ProjectImportFile.OpenedFile opened, User importer, bool addMembers)
    {
        private readonly ProjectExportDTO _content = opened.Content;
        private readonly DateTime _now = DateTime.Now;

        /// <summary>The accounts of the file's people, by their id in the file.</summary>
        private readonly Dictionary<int, User> _people = [];

        private readonly Dictionary<int, ProjectMembership> _projectMembers = [];
        private readonly Dictionary<int, Label> _labels = [];
        private readonly Dictionary<int, Column> _columns = [];
        private readonly Dictionary<int, Card> _cards = [];

        private readonly List<(Card Card, RepeatInfo Repeat)> _repeats = [];
        private readonly List<(Activity Activity, HashSet<int> Members)> _activities = [];
        private readonly List<(LabelActivity Activity, Label Label)> _labelActivities = [];
        private readonly List<(RelatedCardActivity Activity, Card Card)> _relatedCardActivities = [];

        private readonly HashSet<(Card From, Card To, string Category)> _links = [];

        private readonly List<string> _writtenFiles = [];
        private readonly HashSet<string> _usedFiles = [];
        private long _unpacked;
        private int _missingFiles;
        private int _refusedFiles;
        private int _membersWithoutAccount;

        public async Task FindPeopleAsync()
        {
            // 0 is no id: what names nobody must not become theirs.
            var emails = _content.People
                .Where(x => x.Id != 0 && !string.IsNullOrWhiteSpace(x.Email))
                .ToDictionary(x => x.Id, x => x.Email!.Trim().ToUpperInvariant());

            var wanted = emails.Values.Distinct().ToList();
            var accounts = wanted.Count == 0
                ? []
                : await db.Users.Where(x => x.NormalizedEmail != null && wanted.Contains(x.NormalizedEmail)).ToListAsync();

            foreach (var (id, email) in emails)
            {
                if (accounts.FirstOrDefault(x => x.NormalizedEmail == email) is { } account)
                    _people[id] = account;
            }

            _projectMembers[importer.Id] = new ProjectMembership { UserId = importer.Id, ProjectId = 0, IsAdmin = true, AddedAt = _now };

            if (!addMembers)
                return;

            foreach (var member in _content.Members)
            {
                if (_people.TryGetValue(member.UserId, out var account) && !_projectMembers.ContainsKey(account.Id))
                {
                    _projectMembers[account.Id] = new ProjectMembership
                    {
                        UserId = account.Id,
                        ProjectId = 0,
                        IsAdmin = member.IsAdmin,
                        AddedAt = member.AddedAt ?? _now,
                    };
                }
            }

            _membersWithoutAccount = _content.Members
                .Concat(_content.Boards.SelectMany(x => x.Members))
                .Select(x => x.UserId)
                .Distinct()
                .Count(x => !_people.ContainsKey(x));
        }

        public async Task<Project> BuildAsync(string name)
        {
            var project = new Project { Name = name };
            project.Memberships.AddRange(_projectMembers.Values);

            foreach (var board in _content.Boards)
                project.Boards.Add(await BuildAsync(board));

            foreach (var (activity, members) in _activities)
                PointToImported(activity, members);

            foreach (var link in _content.Links)
                Link(link);

            return project;
        }

        /// <summary>Links two cards, from both sides like the app does, also if an edited file has only one.</summary>
        private void Link(ExportLinkDTO source)
        {
            if (CardService.GetOppositeLinkCategory(source.Category) is not { } opposite
                || Find(_cards, source.CardId) is not { } card
                || Find(_cards, source.LinkedCardId) is not { } linked
                || card == linked)
                return;

            Add(card, linked, source.Category);
            Add(linked, card, opposite);

            void Add(Card from, Card to, string category)
            {
                if (_links.Add((from, to, category)))
                    from.LinkedIssuesOne.Add(new CardLink { CardOneId = 0, CardTwo = to, CardTwoId = 0, Category = category });
            }
        }

        public void SetIds()
        {
            foreach (var (card, repeat) in _repeats)
            {
                // Only a column of the card's own board can be a target.
                var target = Find(_columns, repeat.TargetColumnId);
                card.RepeatInfo = repeat.CopyTo(target?.BoardId == card.Column.BoardId ? target.Id : null);
            }

            foreach (var (activity, label) in _labelActivities)
                activity.LabelId = label.Id;

            foreach (var (activity, card) in _relatedCardActivities)
                activity.RelatedCardId = card.Id;
        }

        public IReadOnlyList<string> Notes()
        {
            var notes = new List<string>();

            if (_membersWithoutAccount > 0)
                notes.Add($"{_membersWithoutAccount.WithNoun("member")} in the file {(_membersWithoutAccount == 1 ? "has" : "have")} no account here with their e-mail address, so they weren't added.");

            if (_missingFiles > 0)
            {
                notes.Add(file.HasFiles
                    ? $"{_missingFiles.WithNoun("attachment")} had no file in the archive, so {(_missingFiles == 1 ? "it was" : "they were")} left out."
                    : $"Only a backup's ZIP archive has the attachments' files, so the {_missingFiles.WithNoun("attachment")} in this file {(_missingFiles == 1 ? "was" : "were")} left out.");
            }

            if (_refusedFiles > 0)
                notes.Add($"{_refusedFiles.WithNoun("attachment")} had no name or {(_refusedFiles == 1 ? "was" : "were")} larger than {Constants.Limits.MAX_FILE_SIZE.ToHumanReadableSize()}, so {(_refusedFiles == 1 ? "it was" : "they were")} left out.");

            return notes;
        }

        /// <summary>Deletes the attachments' files written so far, when the import fails.</summary>
        public void DeleteFiles()
        {
            AttachmentService.DeleteFiles(_writtenFiles);
            _writtenFiles.Clear();
        }

        /// <summary>Makes <see cref="DeleteFiles"/> leave the files written so far.</summary>
        public void KeepFiles() => _writtenFiles.Clear();

        private async Task<Board> BuildAsync(ExportBoardDTO source)
        {
            var board = new Board
            {
                Name = source.Name.Trim(),
                Description = source.Description.Trim(),
                Code = source.Code,
                ProjectId = 0,
                DisableSortingAnimations = source.DisableSortingAnimations,
                ArchiveDoneCardsAfterDays = source.ArchiveDoneCardsAfterDays,
            };

            if (addMembers)
            {
                foreach (var member in source.Members)
                {
                    // The importer administers every board as the project's admin.
                    if (_people.TryGetValue(member.UserId, out var account) && account.Id != importer.Id && board.Memberships.All(x => x.UserId != account.Id))
                    {
                        board.Memberships.Add(new BoardMembership
                        {
                            UserId = account.Id,
                            BoardId = 0,
                            IsAdmin = member.IsAdmin,
                            AddedAt = member.AddedAt ?? _now,
                        });
                    }
                }
            }

            // Who can open the board, so who may be named on its cards.
            var members = _projectMembers.Keys.Concat(board.Memberships.Select(x => x.UserId)).ToHashSet();

            var labels = new Dictionary<int, Label>();

            foreach (var sourceLabel in source.Labels)
            {
                var label = new Label
                {
                    Name = sourceLabel.Name.Trim(),
                    TextColor = ColorHelper.ParseColorInputValue(sourceLabel.TextColor)!.Value,
                    BackgroundColor = ColorHelper.ParseColorInputValue(sourceLabel.BackgroundColor)!.Value,
                    BoardId = 0,
                };

                board.Labels.Add(label);

                if (sourceLabel.Id != 0)
                    labels[sourceLabel.Id] = _labels[sourceLabel.Id] = label;
            }

            var numbered = new HashSet<int>();
            var unnumbered = new List<Card>();

            foreach (var (sourceColumn, columnIndex) in source.Columns.Select((x, i) => (x, i)))
            {
                var column = new Column
                {
                    Name = sourceColumn.Name.Trim(),
                    BoardId = 0,
                    Index = columnIndex,
                    MaxCards = sourceColumn.MaxCards,
                    Finished = sourceColumn.Finished,
                    // The two contradict each other, so a column may only be one; finished is the one card history uses.
                    NotReady = sourceColumn.NotReady && !sourceColumn.Finished,
                    Collapsed = sourceColumn.Collapsed,
                    NewCardPlacement = sourceColumn.NewCardPlacement,
                };

                foreach (var (sourceCard, cardIndex) in sourceColumn.Cards.Select((x, i) => (x, i)))
                {
                    var card = await BuildAsync(sourceCard, cardIndex, labels, members);
                    column.Cards.Add(card);

                    if (sourceCard.Number is > 0 and <= Constants.ProjectExport.MAX_CARD_NUMBER && numbered.Add(sourceCard.Number))
                        card.Number = sourceCard.Number;
                    else
                        unnumbered.Add(card);
                }

                board.Columns.Add(column);

                if (sourceColumn.Id != 0)
                    _columns[sourceColumn.Id] = column;
            }

            var next = numbered.Count == 0 ? 1 : numbered.Max() + 1;

            foreach (var card in unnumbered)
                card.Number = next++;

            return board;
        }

        private async Task<Card> BuildAsync(ExportCardDTO source, int index, Dictionary<int, Label> labels, HashSet<int> members)
        {
            var card = new Card
            {
                Name = source.Name.Trim(),
                Description = source.Description,
                Number = 0,
                Index = index,
                ColumnId = 0,
                Priority = source.Priority,
                Deadline = source.Deadline,
                DeadlineProcessed = source.DeadlineProcessed,
                Flagged = source.Flagged,
                SnoozedUntil = source.SnoozedUntil,
                ArchivedAt = source.ArchivedAt,
                CreatedById = Author(source.CreatedById, members),
                CreatedAt = source.CreatedAt ?? _now,
            };

            card.Labels.AddRange(source.LabelIds.Distinct().Select(x => labels.GetValueOrDefault(x)).OfType<Label>());
            card.Assignees.AddRange(Assignees(source.AssigneeIds, members));

            foreach (var subtask in source.Subtasks)
            {
                var newSubtask = new Subtask { Text = subtask.Text.Trim(), Completed = subtask.Completed, Index = card.Subtasks.Count, CardId = 0 };
                newSubtask.Assignees.AddRange(Assignees(subtask.AssigneeIds, members));
                card.Subtasks.Add(newSubtask);
            }

            // One already due would be mailed the moment the import is done, likely long after it mattered.
            foreach (var at in source.Reminders.Where(x => x > _now))
                card.Reminders.Add(new Reminder { At = at, CardId = 0 });

            if (source.Repeat is { } repeat && Enum.IsDefined(repeat.Type) && Enum.IsDefined(repeat.CardPlacement))
                _repeats.Add((card, repeat));

            foreach (var comment in source.Comments)
            {
                var newComment = new Comment
                {
                    Text = comment.Text.Trim(),
                    CreatedById = Author(comment.AuthorId, members),
                    CardId = 0,
                    CreatedAt = comment.CreatedAt ?? _now,
                };

                foreach (var attachment in comment.Attachments)
                    await AttachAsync(card, attachment, newComment);

                // Like in the app, a comment has text, files or both.
                if (newComment.Text.Length > 0 || newComment.Attachments.Count > 0)
                    card.Comments.Add(newComment);
            }

            foreach (var attachment in source.Attachments)
                await AttachAsync(card, attachment);

            foreach (var record in source.TimeRecords)
            {
                // A timer that was running stops when the export was made, not whenever someone notices.
                var endedAt = record.EndedAt ?? _content.ExportedAt ?? _now;

                card.TimeRecords.Add(new TimeRecord
                {
                    UserId = Author(record.UserId, members),
                    CardId = 0,
                    StartedAt = record.StartedAt,
                    EndedAt = endedAt < record.StartedAt ? record.StartedAt : endedAt,
                });
            }

            foreach (var activity in source.Activities.Where(x => x is not GenericActivity))
            {
                activity.UserId = Author(activity.UserId, members);
                card.Activities.Add(activity);
                _activities.Add((activity, members));
            }

            if (source.Id != 0)
                _cards[source.Id] = card;

            return card;
        }

        /// <summary>
        /// Points what an activity mentions by id at what replaces it, or at nothing if it isn't in the file. Ids that
        /// only exist after saving are set by <see cref="SetIds"/>. Every id an activity can hold is handled here, so
        /// none points at something unrelated that happens to have the same id here.
        /// </summary>
        private void PointToImported(Activity activity, HashSet<int> members)
        {
            switch (activity)
            {
                case CardMovedActivity moved:
                    (moved.FromColumn, moved.FromColumnId) = (Find(_columns, moved.FromColumnId), null);
                    (moved.ToColumn, moved.ToColumnId) = (Find(_columns, moved.ToColumnId), null);
                    break;
                case AssigneeActivity assignee:
                    assignee.AssigneeId = Resolve(assignee.AssigneeId, members)?.Id;
                    break;
                case SubtaskAssigneeActivity assignee:
                    assignee.AssigneeId = Resolve(assignee.AssigneeId, members)?.Id;
                    break;
                case LabelActivity label:
                    if (Find(_labels, label.LabelId) is { } imported)
                        _labelActivities.Add((label, imported));

                    label.LabelId = null;
                    break;
                case RelatedCardActivity related:
                    if (Find(_cards, related.RelatedCardId) is { } card)
                        _relatedCardActivities.Add((related, card));

                    related.RelatedCardId = null;
                    break;
            }
        }

        /// <summary>Unpacks an attachment of the card, or of one of its comments, unless it has to be left out.</summary>
        private async Task AttachAsync(Card card, ExportAttachmentDTO source, Comment? comment = null)
        {
            // A file is used once, so an archive can't unpack one file into many.
            if (opened.FindFile(source.File) is not { } entry || !_usedFiles.Add(entry.FullName))
            {
                _missingFiles++;
                return;
            }

            if (AttachmentService.CheckFile(source.Name, entry.Length) is not null)
            {
                _refusedFiles++;
                return;
            }

            // The size an entry states can be a lie, so what comes out of it is what's limited.
            var limit = Math.Min(Constants.Limits.MAX_FILE_SIZE, file.MaxUnpackedSize - _unpacked);

            await using var content = entry.Open();
            var verified = new VerifiedStream(content, limit);
            var saved = await AttachmentService.WriteAsync(new AttachmentService.Upload(verified, source.Name, entry.Length), _writtenFiles);
            _unpacked += verified.Position;

            // Better no import than a backup restored with a damaged file.
            verified.Verify(entry);

            var attachment = new Attachment
            {
                FileName = saved.FileName,
                OriginalName = saved.OriginalName,
                CardId = 0,
                CreatedAt = source.CreatedAt ?? _now,
            };

            card.Attachments.Add(attachment);
            comment?.Attachments.Add(attachment);
        }

        /// <summary>The account of the person with this id in the file, if they can open the board.</summary>
        private User? Resolve(int? personId, HashSet<int> members) =>
            personId is { } id && _people.TryGetValue(id, out var account) && members.Contains(account.Id) ? account : null;

        /// <summary>Who did something: the person, if they can open the board, otherwise the importer.</summary>
        private int Author(int? personId, HashSet<int> members) => Resolve(personId, members)?.Id ?? importer.Id;

        private IEnumerable<User> Assignees(IEnumerable<int> personIds, HashSet<int> members) =>
            personIds.Select(x => Resolve(x, members)).OfType<User>().DistinctBy(x => x.Id);

        private static T? Find<T>(Dictionary<int, T> imported, int? id) where T : class =>
            id is { } key && imported.TryGetValue(key, out var value) ? value : null;
    }
}
