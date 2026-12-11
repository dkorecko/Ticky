using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Ticky.Internal.Data;
using Ticky.Base.DTOs;

namespace Ticky.Units;

/// <summary>Who may create, change, clone and delete boards and projects.</summary>
public class BoardServiceTest
{
    private TestDatabase _db = null!;
    private BoardService _boards = null!;
    private ProjectService _projects = null!;

    [SetUp]
    public async Task Setup()
    {
        _db = await TestDatabase.CreateAsync();
        _boards = new BoardService(_db.Factory);
        _projects = new ProjectService(_db.Factory);
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    #region Boards

    [Test]
    public async Task Create_ProjectAdmin_AddsBoardWithDefaultLabels()
    {
        var result = await _boards.CreateAsync(_db.ProjectId, _db.ProjectAdminId, new(" Roadmap ", "Plans", "RM"));

        using var db = _db.CreateDbContext();
        var board = await db.Boards.Include(x => x.Labels).SingleAsync(x => x.Id == result.Value!.Id);

        Assert.That(board.Name, Is.EqualTo("Roadmap"));
        Assert.That(board.Labels.Select(x => x.Name), Is.EquivalentTo(new[] { "Bug", "Feature", "Enhancement" }));
    }

    [TestCase("project member", OperationStatus.Forbidden)]
    [TestCase("board admin", OperationStatus.NotFound)]
    [TestCase("outsider", OperationStatus.NotFound)]
    public async Task Create_NotAProjectAdmin_Refused(string who, OperationStatus status)
    {
        var userId = who switch
        {
            "project member" => _db.ProjectMemberId,
            "board admin" => _db.BoardAdminId,
            _ => _db.OutsiderId,
        };

        Assert.That((await _boards.CreateAsync(_db.ProjectId, userId, new("New", "", "NEW"))).Status, Is.EqualTo(status));
    }

    [TestCase("")]
    [TestCase("toolong")]
    [TestCase("abc")]
    [TestCase("A1")]
    public async Task Create_BadCode_Invalid(string code)
    {
        var result = await _boards.CreateAsync(_db.ProjectId, _db.ProjectAdminId, new("New", "", code));

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(result.Field, Is.EqualTo(nameof(Board.Code)));
    }

    [TestCase("board admin", true)]
    [TestCase("project admin", true)]
    [TestCase("board member", false)]
    [TestCase("project member", false)]
    public async Task Update_OnlyAdmins(string who, bool allowed)
    {
        var userId = who switch
        {
            "board admin" => _db.BoardAdminId,
            "project admin" => _db.ProjectAdminId,
            "board member" => _db.BoardMemberId,
            _ => _db.ProjectMemberId,
        };

        var result = await _boards.UpdateAsync(_db.BoardId, userId, new() { Name = "Renamed", DisableSortingAnimations = true });

        using var db = _db.CreateDbContext();
        var board = await db.Boards.SingleAsync(x => x.Id == _db.BoardId);

        Assert.That(result.Status, Is.EqualTo(allowed ? OperationStatus.Succeeded : OperationStatus.Forbidden));
        Assert.That(board.Name, Is.EqualTo(allowed ? "Renamed" : "Board"));
        Assert.That(board.DisableSortingAnimations, Is.EqualTo(allowed));
    }

    [TestCase(-1, false)]
    [TestCase(0, true)]
    [TestCase(30, true)]
    [TestCase(3650, true)]
    [TestCase(3651, false)]
    public async Task Update_ArchiveDays_InRangeOnly(int days, bool valid)
    {
        var result = await _boards.UpdateAsync(_db.BoardId, _db.BoardAdminId, new() { ArchiveDoneCardsAfterDays = days });

        using var db = _db.CreateDbContext();
        var board = await db.Boards.SingleAsync(x => x.Id == _db.BoardId);

        Assert.That(result.Status, Is.EqualTo(valid ? OperationStatus.Succeeded : OperationStatus.Invalid));
        Assert.That(board.ArchiveDoneCardsAfterDays, Is.EqualTo(valid ? days : 0));
    }

    [Test]
    public async Task Update_RoleTakenAway_ForbiddenAtOnce()
    {
        using (var db = _db.CreateDbContext())
        {
            (await db.BoardMemberships.SingleAsync(x => x.UserId == _db.BoardAdminId)).IsAdmin = false;
            await db.SaveChangesAsync();
        }

        Assert.That((await _boards.UpdateAsync(_db.BoardId, _db.BoardAdminId, new() { Name = "Late" })).Status, Is.EqualTo(OperationStatus.Forbidden));
    }

    [Test]
    public async Task Update_ProjectAdminWithBoardMemberRole_Forbidden()
    {
        // A board membership decides over the project role, so a project admin added to the board as a plain member
        // can open it but not manage it.
        using (var db = _db.CreateDbContext())
        {
            db.BoardMemberships.Add(new BoardMembership { UserId = _db.ProjectAdminId, BoardId = _db.BoardId, IsAdmin = false, AddedAt = DateTime.Now });
            await db.SaveChangesAsync();
        }

        var result = await _boards.UpdateAsync(_db.BoardId, _db.ProjectAdminId, new() { Name = "Renamed" });

        using var check = _db.CreateDbContext();
        Assert.That(result.Status, Is.EqualTo(OperationStatus.Forbidden));
        Assert.That((await check.Boards.SingleAsync(x => x.Id == _db.BoardId)).Name, Is.EqualTo("Board"));
    }

    [Test]
    public async Task Delete_BoardMember_ForbiddenAndAdmin_Deletes()
    {
        Assert.That((await _boards.DeleteAsync(_db.BoardId, _db.BoardMemberId)).Status, Is.EqualTo(OperationStatus.Forbidden));
        Assert.That((await _boards.DeleteAsync(_db.BoardId, _db.BoardAdminId)).Succeeded, Is.True);

        using var db = _db.CreateDbContext();
        Assert.That(await db.Boards.AnyAsync(), Is.False);
        Assert.That(await db.Cards.AnyAsync(), Is.False);
    }

    [Test]
    public async Task SetFavorite_TwiceThenOff_KeepsOneThenNone()
    {
        await _boards.SetFavoriteAsync(_db.BoardId, _db.BoardMemberId, true);
        await _boards.SetFavoriteAsync(_db.BoardId, _db.BoardMemberId, true);

        using (var db = _db.CreateDbContext())
            Assert.That(await db.Favorites.CountAsync(), Is.EqualTo(1));

        await _boards.SetFavoriteAsync(_db.BoardId, _db.BoardMemberId, false);

        using var check = _db.CreateDbContext();
        Assert.That(await check.Favorites.CountAsync(), Is.Zero);
        Assert.That((await _boards.SetFavoriteAsync(_db.BoardId, _db.OutsiderId, true)).Status, Is.EqualTo(OperationStatus.NotFound));
    }

    [Test]
    public async Task Clone_IntoProjectYouDontAdminister_Invalid()
    {
        // The board admin administers the board but not its project.
        var result = await _boards.CloneAsync(_db.BoardId, _db.BoardAdminId, _db.ProjectId, "CPY");

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(result.Field, Is.EqualTo("TargetProjectId"));
    }

    [Test]
    public async Task Clone_KeepsArchivedCardsAndTheArchiveSetting()
    {
        var archivedAt = new DateTime(2026, 11, 1, 9, 0, 0);

        using (var db = _db.CreateDbContext())
        {
            (await db.Boards.SingleAsync(x => x.Id == _db.BoardId)).ArchiveDoneCardsAfterDays = 14;
            (await db.Cards.SingleAsync(x => x.Id == _db.CardIds[0])).ArchivedAt = archivedAt;
            await db.SaveChangesAsync();
        }

        var result = await _boards.CloneAsync(_db.BoardId, _db.ProjectAdminId, _db.ProjectId, "CPY");

        using var check = _db.CreateDbContext();
        var copy = await check.Boards.Include(x => x.Columns).ThenInclude(x => x.Cards).SingleAsync(x => x.Id == result.Value!.Id);
        var cards = copy.Columns.SelectMany(x => x.Cards).ToList();

        Assert.That(copy.ArchiveDoneCardsAfterDays, Is.EqualTo(14));
        Assert.That(cards.Where(x => x.ArchivedAt != null).Select(x => (x.Name, x.ArchivedAt)), Is.EqualTo(new[] { ("Card 1", (DateTime?)archivedAt) }));
    }

    [Test]
    public async Task Clone_CopiesCardsAndPointsRepeatsAtTheCopiedColumns()
    {
        using (var db = _db.CreateDbContext())
        {
            var card = await db.Cards.SingleAsync(x => x.Id == _db.CardIds[0]);
            card.RepeatInfo = new() { Type = RepeatType.Daily, Time = new TimeOnly(9, 0), CardPlacement = CardPlacement.Top, TargetColumnId = _db.ColumnId };
            db.Subtasks.Add(new Subtask { CardId = card.Id, Text = "Step", Index = 0 });

            // The same person and label on two cards: the copies must share them without clashing.
            var label = new Label { Name = "Bug", BoardId = _db.BoardId, TextColor = System.Drawing.Color.White, BackgroundColor = System.Drawing.Color.Red };
            var member = await db.Users.SingleAsync(x => x.Id == _db.BoardMemberId);

            foreach (var other in await db.Cards.Include(x => x.Labels).Include(x => x.Assignees).Where(x => _db.CardIds.Take(2).Contains(x.Id)).ToListAsync())
            {
                other.Labels.Add(label);
                other.Assignees.Add(member);
            }

            await db.SaveChangesAsync();
        }

        var result = await _boards.CloneAsync(_db.BoardId, _db.ProjectAdminId, _db.ProjectId, "CPY");

        using var check = _db.CreateDbContext();
        var copy = await check.Boards
            .Include(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Subtasks)
            .Include(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Labels)
            .Include(x => x.Columns).ThenInclude(x => x.Cards).ThenInclude(x => x.Assignees)
            .Include(x => x.Labels)
            .Include(x => x.Memberships)
            .SingleAsync(x => x.Id == result.Value!.Id);
        var copiedColumn = copy.Columns.Single();
        var repeating = copiedColumn.Cards.Single(x => x.RepeatInfo != null);

        Assert.Multiple(() =>
        {
            Assert.That(copy.Name, Is.EqualTo("Copy of Board"));
            Assert.That(copy.Code, Is.EqualTo("CPY"));
            Assert.That(copiedColumn.Cards, Has.Count.EqualTo(3));
            Assert.That(repeating.Subtasks.Single().Text, Is.EqualTo("Step"));
            Assert.That(repeating.RepeatInfo!.TargetColumnId, Is.EqualTo(copiedColumn.Id));
            Assert.That(copy.Memberships.Select(x => x.UserId), Is.EquivalentTo(new[] { _db.BoardAdminId, _db.BoardMemberId }));
            Assert.That(copiedColumn.Cards.Count(x => x.Assignees.Any(a => a.Id == _db.BoardMemberId)), Is.EqualTo(2));
            Assert.That(copiedColumn.Cards.SelectMany(x => x.Labels).Select(x => x.Id).Distinct(), Is.EqualTo(new[] { copy.Labels.Single().Id }));
        });
    }

    #endregion

    #region Visits

    [Test]
    public async Task RecordVisit_Twice_KeepsOneRowWithTheLaterTime()
    {
        Assert.That((await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId)).Succeeded, Is.True);
        var id = (await GetVisitsAsync()).Single().Id;
        await BackdateVisitsAsync();

        Assert.That((await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId)).Succeeded, Is.True);

        var visit = (await GetVisitsAsync()).Single();
        using var db = _db.CreateDbContext();
        Assert.That(visit.Id, Is.EqualTo(id));
        Assert.That(visit.VisitTime, Is.EqualTo(DateTime.Now).Within(TimeSpan.FromMinutes(1)));
        Assert.That((await db.Users.SingleAsync(x => x.Id == _db.BoardMemberId)).LastVisitedBoardId, Is.EqualTo(_db.BoardId));
    }

    [Test]
    public async Task RecordVisit_LeavesOtherBoardsAndUsersAlone()
    {
        var other = await _db.AddOtherBoardAsync(_db.BoardMemberId);
        await _boards.RecordVisitAsync(other.BoardId, _db.BoardMemberId);
        await _boards.RecordVisitAsync(_db.BoardId, _db.BoardAdminId);
        await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId);
        await BackdateVisitsAsync();

        await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId);

        var updated = (await GetVisitsAsync()).Single(x => x.VisitTime.Year > 2000);
        Assert.That((updated.BoardId, updated.UserId), Is.EqualTo((_db.BoardId, _db.BoardMemberId)));

        using var db = _db.CreateDbContext();
        var lastBoards = await db.Users.Where(x => x.LastVisitedBoardId != null).ToDictionaryAsync(x => x.Id, x => x.LastVisitedBoardId);
        Assert.That(lastBoards, Is.EquivalentTo(new Dictionary<int, int?> { [_db.BoardAdminId] = _db.BoardId, [_db.BoardMemberId] = _db.BoardId }));
    }

    [Test]
    public async Task RecordVisit_NoAccess_NotFoundAndNothingRecorded()
    {
        Assert.That((await _boards.RecordVisitAsync(_db.BoardId, _db.OutsiderId)).Status, Is.EqualTo(OperationStatus.NotFound));

        using var db = _db.CreateDbContext();
        Assert.That(await GetVisitsAsync(), Is.Empty);
        Assert.That(await db.Users.AnyAsync(x => x.LastVisitedBoardId != null), Is.False);
    }

    [Test]
    public async Task RecordVisit_RowReplacedByAnotherLoad_DoesNotThrow()
    {
        await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId);

        // The other load replaces the row, the way visits were recorded before, after this one has read it.
        var interleaved = await RecordVisitWithAsync(async () =>
        {
            using var db = _db.CreateDbContext();
            await db.LastVisits.ExecuteDeleteAsync();
            db.LastVisits.Add(new LastVisit { BoardId = _db.BoardId, UserId = _db.BoardMemberId, VisitTime = DateTime.Now });
            await db.SaveChangesAsync();
        });

        Assert.That(interleaved, Is.True);
        Assert.That(await GetVisitsAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task RecordVisit_TwoFirstVisitsAtOnce_LaterVisitUpdatesBothRows()
    {
        var interleaved = await RecordVisitWithAsync(() => _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId));

        Assert.That(interleaved, Is.True);
        Assert.That(await GetVisitsAsync(), Has.Count.EqualTo(2));

        await BackdateVisitsAsync();
        await _boards.RecordVisitAsync(_db.BoardId, _db.BoardMemberId);

        Assert.That((await GetVisitsAsync()).Select(x => x.VisitTime), Has.All.GreaterThan(new DateTime(2001, 1, 1)));
    }

    private async Task<List<LastVisit>> GetVisitsAsync()
    {
        using var db = _db.CreateDbContext();
        return await db.LastVisits.AsNoTracking().ToListAsync();
    }

    private async Task BackdateVisitsAsync()
    {
        using var db = _db.CreateDbContext();
        await db.LastVisits.ExecuteUpdateAsync(x => x.SetProperty(y => y.VisitTime, new DateTime(2000, 1, 1)));
    }

    /// <summary>Records a visit, running <paramref name="otherLoad"/> after it has read the visits and before it writes them.</summary>
    private async Task<bool> RecordVisitWithAsync(Func<Task> otherLoad)
    {
        using var seed = _db.CreateDbContext();
        var interceptor = new BeforeVisitWrite(otherLoad);
        var options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .AddInterceptors(interceptor)
            .Options;
        var factory = new Mock<IDbContextFactory<DataContext>>();
        factory.Setup(x => x.CreateDbContext()).Returns(() => new DataContext(options));

        await new BoardService(factory.Object).RecordVisitAsync(_db.BoardId, _db.BoardMemberId);
        return interceptor.Ran;
    }

    private sealed class BeforeVisitWrite(Func<Task> action) : ISaveChangesInterceptor, IDbCommandInterceptor
    {
        public bool Ran { get; private set; }

        public async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RunOnceAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"LastVisits\""))
                await RunOnceAsync();

            return result;
        }

        private async Task RunOnceAsync()
        {
            if (Ran)
                return;

            Ran = true;
            await action();
        }
    }

    #endregion

    #region Projects

    [Test]
    public async Task CreateProject_MakesTheCreatorItsAdmin()
    {
        var result = await _projects.CreateAsync(_db.OutsiderId, "Mine");

        using var db = _db.CreateDbContext();
        var membership = await db.ProjectMemberships.SingleAsync(x => x.ProjectId == result.Value!.Id);

        Assert.That(membership.UserId, Is.EqualTo(_db.OutsiderId));
        Assert.That(membership.IsAdmin, Is.True);
    }

    [Test]
    public async Task RenameAndDeleteProject_OnlyItsAdmins()
    {
        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await _projects.RenameAsync(_db.ProjectId, _db.ProjectMemberId, "No")).Status, Is.EqualTo(OperationStatus.Forbidden));
            Assert.That((await _projects.RenameAsync(_db.ProjectId, _db.BoardAdminId, "No")).Status, Is.EqualTo(OperationStatus.NotFound));
            Assert.That((await _projects.DeleteAsync(_db.ProjectId, _db.ProjectMemberId)).Status, Is.EqualTo(OperationStatus.Forbidden));
            Assert.That((await _projects.RenameAsync(_db.ProjectId, _db.ProjectAdminId, " Yes ")).Value!.Name, Is.EqualTo("Yes"));
            Assert.That((await _projects.DeleteAsync(_db.ProjectId, _db.ProjectAdminId)).Succeeded, Is.True);
        });

        using var db = _db.CreateDbContext();
        Assert.That(await db.Projects.AnyAsync(), Is.False);
    }

    #endregion
}
