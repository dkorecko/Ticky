using Microsoft.EntityFrameworkCore;
using Ticky.Internal.Services.Hosted;

namespace Ticky.Units;

/// <summary>Which cards the cleanup job archives for boards that archive their done cards.</summary>
public class ArchiveDoneCardsTest
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);

    private TestDatabase _db = null!;
    private int _doneId;

    [SetUp]
    public async Task Setup()
    {
        _db = await TestDatabase.CreateAsync();
        _doneId = await _db.AddColumnAsync("Done", finished: true);

        using var db = _db.CreateDbContext();
        (await db.Boards.SingleAsync(x => x.Id == _db.BoardId)).ArchiveDoneCardsAfterDays = 7;
        await db.SaveChangesAsync();
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    /// <summary>Adds a card created that many days before <see cref="Now"/>.</summary>
    private async Task<int> AddCardAsync(int columnId, double createdDaysAgo, DateTime? snoozedUntil = null)
    {
        using var db = _db.CreateDbContext();
        var card = new Card
        {
            Name = "Done thing",
            Number = 100 + await db.Cards.CountAsync(),
            Index = 0,
            ColumnId = columnId,
            CreatedById = _db.BoardMemberId,
            CreatedAt = Now.AddDays(-createdDaysAgo),
            SnoozedUntil = snoozedUntil,
        };
        db.Cards.Add(card);
        await db.SaveChangesAsync();
        return card.Id;
    }

    private async Task LogAsync(int cardId, Activity activity, double daysAgo)
    {
        using var db = _db.CreateDbContext();
        activity.CardId = cardId;
        activity.UserId = _db.BoardMemberId;
        db.Activities.Add(activity);
        await db.SaveChangesAsync();
        // CreatedAt can only be set on creation, and the entity gives it a default; set it in the database instead.
        await db.Activities.Where(x => x.Id == activity.Id).ExecuteUpdateAsync(x => x.SetProperty(a => a.CreatedAt, Now.AddDays(-daysAgo)));
    }

    private async Task<int> RunAsync()
    {
        using var db = _db.CreateDbContext();
        return await CleanupHostedService.ArchiveDoneCardsAsync(db, Now);
    }

    private async Task<Card> CardAsync(int cardId)
    {
        using var db = _db.CreateDbContext();
        return await db.Cards.Include(x => x.Activities).SingleAsync(x => x.Id == cardId);
    }

    [Test]
    public async Task DoneLongEnough_ArchivedWithActivityByTheCreator()
    {
        var cardId = await AddCardAsync(_doneId, createdDaysAgo: 8);

        Assert.That(await RunAsync(), Is.EqualTo(1));

        var card = await CardAsync(cardId);
        Assert.That(card.ArchivedAt, Is.EqualTo(Now));
        Assert.That(card.Activities.Single(), Is.TypeOf<AutoArchivedActivity>());
        Assert.That(card.Activities.Single().UserId, Is.EqualTo(_db.BoardMemberId));
        Assert.That(await RunAsync(), Is.Zero, "Archived cards aren't archived again.");
    }

    [Test]
    public async Task NotDoneLongEnough_Kept()
    {
        var cardId = await AddCardAsync(_doneId, createdDaysAgo: 6.9);

        Assert.That(await RunAsync(), Is.Zero);
        Assert.That((await CardAsync(cardId)).ArchivedAt, Is.Null);
    }

    [Test]
    public async Task ColumnNotDone_Kept()
    {
        await AddCardAsync(_db.ColumnId, createdDaysAgo: 30);

        Assert.That(await RunAsync(), Is.Zero);
    }

    [Test]
    public async Task SettingOff_Kept()
    {
        await AddCardAsync(_doneId, createdDaysAgo: 30);

        using (var db = _db.CreateDbContext())
        {
            (await db.Boards.SingleAsync(x => x.Id == _db.BoardId)).ArchiveDoneCardsAfterDays = 0;
            await db.SaveChangesAsync();
        }

        Assert.That(await RunAsync(), Is.Zero);
    }

    [Test]
    public async Task Snoozed_Kept()
    {
        await AddCardAsync(_doneId, createdDaysAgo: 30, snoozedUntil: Now.AddDays(1));

        Assert.That(await RunAsync(), Is.Zero);
    }

    [Test]
    public async Task OldCardMovedInRecently_CountsFromTheMove()
    {
        var cardId = await AddCardAsync(_doneId, createdDaysAgo: 30);
        await LogAsync(cardId, new CardMovedActivity { ToColumnId = _db.ColumnId }, daysAgo: 20);
        await LogAsync(cardId, new CardMovedActivity { ToColumnId = _doneId }, daysAgo: 3);

        Assert.That(await RunAsync(), Is.Zero);
    }

    [Test]
    public async Task MovedInLongAgo_ArchivedDespiteLaterMovesElsewhereBeingOlder()
    {
        var cardId = await AddCardAsync(_doneId, createdDaysAgo: 30);
        // Only moves into its current column count; this one is from before it went there.
        await LogAsync(cardId, new CardMovedActivity { ToColumnId = _db.ColumnId }, daysAgo: 25);
        await LogAsync(cardId, new CardMovedActivity { ToColumnId = _doneId }, daysAgo: 10);

        Assert.That(await RunAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task UnarchivedRecently_CountsFromTheUnarchiving()
    {
        var cardId = await AddCardAsync(_doneId, createdDaysAgo: 30);
        await LogAsync(cardId, new UnarchivedActivity(), daysAgo: 1);

        Assert.That(await RunAsync(), Is.Zero);
    }
}
