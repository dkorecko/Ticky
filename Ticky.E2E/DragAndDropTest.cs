using NUnit.Framework.Interfaces;
using Ticky.Base;

namespace Ticky.E2E;

/// <summary>
/// Dragging cards with a real mouse in a real browser: what the user does, Sortable moving elements around and the
/// server rendering the same elements all overlap, which nothing but a browser shows.
/// </summary>
public class DragAndDropTest
{
    private TickyApp _app = null!;
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IBrowserContext _context = null!;
    private string _baseUrl = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        _app = await TickyApp.StartAsync();
        _baseUrl = $"http://127.0.0.1:{_app.Port}";
        _playwright = await Playwright.CreateAsync();
        // The installed Chrome, so that no browser has to be downloaded.
        _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = "chrome" });
        _context = await _browser.NewContextAsync(new() { ViewportSize = new() { Width = 1500, Height = 900 } });

        var page = await _context.NewPageAsync();
        await page.GotoAsync($"{_baseUrl}/auth/login");
        await page.FillAsync("[name='Input.Email']", Constants.Defaults.ADMIN_EMAIL);
        await page.FillAsync("[name='Input.Password']", Constants.Defaults.ADMIN_PASSWORD);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => !url.Contains("/auth/"));
        await page.CloseAsync();
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (_browser is not null)
            await _browser.CloseAsync();

        _playwright?.Dispose();

        if (_app is not null)
            await _app.DisposeAsync();
    }

    [TearDown]
    public async Task CleanUpAsync()
    {
        foreach (var page in _context.Pages.ToList())
            await page.CloseAsync();

        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed)
            TestContext.Out.WriteLine(_app.Output);
    }

    private Task<TestBoard> CreateBoardAsync() => TestBoard.CreateAsync(_context.APIRequest, _baseUrl, columns: 3, cards: 4);

    private Task<BoardPage> OpenAsync(TestBoard board) => BoardPage.OpenAsync(_context, _baseUrl, board);

    private Task<BoardPage> OpenAsync(TestBoard board, SlowConnection connection) =>
        BoardPage.OpenAsync(_context, $"http://127.0.0.1:{connection.Port}", board);

    private static async Task AssertNothingWentWrongAsync(BoardPage page)
    {
        Assert.That(await page.LostCardsAsync(), Is.Empty, "A card disappeared while it was being dragged.");
        Assert.That(page.Errors, Is.Empty);
        await page.AssertMatchesServerAsync();
    }

    [Test]
    public async Task Card_DraggedAgainRightAfterADrop_IsNotLost([Values(0, 25, 150)] int delay, [Values(0, 100, 300)] int gap)
    {
        var board = await CreateBoardAsync();
        using var connection = new SlowConnection(_app.Port, TimeSpan.FromMilliseconds(delay));
        var page = await OpenAsync(board, connection);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        for (var drag = 1; drag <= 8; drag++)
        {
            // Finally somewhere new, so that the board matches what's saved only once the last move is.
            var column = board.Columns[drag == 8 ? 2 : drag % 2];
            await page.DragAsync(card, column);
            await Task.Delay(gap);

            Assert.That(await page.PickUpsAsync(), Is.EqualTo(drag), $"Drag {drag} didn't start.");
            await page.AssertInColumnAsync(card, column, $"Drag {drag} went wrong.");
        }

        await AssertNothingWentWrongAsync(page);
        await page.AssertInColumnAsync(card, board.Columns[2], "The last move was taken back.");
    }

    [Test]
    public async Task Card_DraggedAgainWhileTheBoardRendersTheDrop_IsNotLost()
    {
        var board = await CreateBoardAsync();
        using var connection = new SlowConnection(_app.Port, TimeSpan.FromMilliseconds(150));
        var page = await OpenAsync(board, connection);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        for (var drag = 1; drag <= 4; drag++)
        {
            // Finally somewhere new, so that the board matches what's saved only once the last move is.
            var column = board.Columns[drag == 4 ? 2 : drag % 2];
            // Slow enough for the card to be picked up once it's rendered, with some of the way left.
            await page.DragAsync(card, column, stepDuration: 100);
            // The board asks for the render after a second (QUIET_MS in SortableList.razor.js), and gets it 300 ms later.
            await Task.Delay(1100);

            Assert.That(await page.PickUpsAsync(), Is.EqualTo(drag), $"Drag {drag} didn't start.");
            await page.AssertInColumnAsync(card, column, $"Drag {drag} went wrong.");
        }

        await AssertNothingWentWrongAsync(page);
        await page.AssertInColumnAsync(card, board.Columns[2], "The last move was taken back.");
    }

    [Test]
    public async Task Cards_MovedAtRandom_EndUpWhereTheyWereDropped([Values(1, 2, 3)] int seed)
    {
        // Including gaps after which the board just renders the drop before.
        int[] gaps = [0, 50, 200, 900, 1010, 1060];
        var random = new Random(seed);
        var board = await CreateBoardAsync();
        var page = await OpenAsync(board);
        var droppedIn = new Dictionary<int, int>();

        for (var drag = 1; drag <= 25; drag++)
        {
            var from = board.Columns[random.Next(board.Columns.Count)];
            var to = board.Columns[random.Next(board.Columns.Count)];
            var cards = await page.CardsAsync(from);
            var (pick, position, lower, gap) = (random.Next(100), random.Next(3), random.Next(2) == 0, gaps[random.Next(gaps.Length)]);

            if (cards.Length == 0)
                continue;

            // One of the first few, as the others may be scrolled out of sight.
            var card = cards[pick % Math.Min(cards.Length, 4)];
            await page.DragAsync(card, to, position, lower);
            await page.AssertInColumnAsync(card, to, $"Drag {drag} went wrong.");
            droppedIn[card] = to;
            await Task.Delay(gap);
        }

        await AssertNothingWentWrongAsync(page);

        foreach (var (card, column) in droppedIn)
            await page.AssertInColumnAsync(card, column, "A move was taken back.");
    }

    [Test]
    public async Task Card_AfterADrop_DoesNotFlicker()
    {
        var board = await CreateBoardAsync();
        using var connection = new SlowConnection(_app.Port, TimeSpan.FromMilliseconds(150));
        var page = await OpenAsync(board, connection);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        await page.DragAsync(card, board.Columns[1]);
        await page.WatchAsync(card);
        // Long enough for the move to be saved, and for the board to load and render it.
        await Task.Delay(3000);

        Assert.That(await page.SeenAsync(), Is.EqualTo(new[] { $"column_{board.Columns[1]}" }));
        await AssertNothingWentWrongAsync(page);
        await page.AssertInColumnAsync(card, board.Columns[1]);
    }

    [Test]
    public async Task Card_DroppedOnAFullColumn_GoesBack()
    {
        var board = await CreateBoardAsync();
        await board.SetColumnLimitAsync(board.Columns[1], 4);
        var page = await OpenAsync(board);
        var cards = await page.CardsAsync(board.Columns[0]);

        await page.DragAsync(cards[1], board.Columns[1]);

        await page.Page.GetByText("already full").First.WaitForAsync();
        await AssertNothingWentWrongAsync(page);
        Assert.That(await page.CardsAsync(board.Columns[0]), Is.EqualTo(cards));
    }

    [Test]
    public async Task Card_RefusedByTheServer_GoesBack()
    {
        var board = await CreateBoardAsync();
        await board.SetColumnLimitAsync(board.Columns[1], 4);
        var page = await OpenAsync(board);
        var card = (await page.CardsAsync(board.Columns[0]))[1];

        // Hides the cards of the full column, so that only the server knows it's full.
        await page.Page.Locator("[title='Filter cards']:visible").ClickAsync();
        await page.Page.FillAsync("#text", "Card 2 of column 1");
        await page.Page.WaitForFunctionAsync("() => document.querySelectorAll('.task-card').length === 1");

        await page.DragAsync(card, board.Columns[1]);

        await page.Page.GetByText("The column is full").First.WaitForAsync();
        await page.WaitUntilInColumnAsync(card, board.Columns[0]);
        Assert.That(await page.LostCardsAsync(), Is.Empty);
        Assert.That(page.Errors, Is.Empty);
    }

    [Test]
    public async Task Card_WhoseMoveIsStillBeingSaved_StaysWhereItWasDroppedWhenTheBoardReloads()
    {
        var board = await CreateBoardAsync();
        var page = await OpenAsync(board);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        await using (await _app.HoldBackCardChangesAsync())
        {
            await page.DragAsync(card, board.Columns[1]);
            await page.WatchAsync(card);
            // Makes the board reload, with the card where it was before.
            await board.RenameColumnAsync(board.Columns[2], "Renamed");
            await Task.Delay(2500);
        }

        await page.Page.GetByText("Renamed").WaitForAsync();
        Assert.That(await page.SeenAsync(), Is.EqualTo(new[] { $"column_{board.Columns[1]}" }));
        await AssertNothingWentWrongAsync(page);
        await page.AssertInColumnAsync(card, board.Columns[1]);
    }

    [Test]
    public async Task Card_MovedOnAnotherPage_MovesHere()
    {
        var board = await CreateBoardAsync();
        var page = await OpenAsync(board);
        var other = await OpenAsync(board);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        await other.DragAsync(card, board.Columns[2]);

        await page.WaitUntilInColumnAsync(card, board.Columns[2]);
        await AssertNothingWentWrongAsync(page);
        await page.AssertInColumnAsync(card, board.Columns[2]);
    }

    [Test]
    public async Task Card_MovedOnAnotherPageWhileHeld_StaysInHand()
    {
        var board = await CreateBoardAsync();
        var page = await OpenAsync(board);
        var other = await OpenAsync(board);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        await page.PickUpAsync(card, board.Columns[1]);
        await other.DragAsync(card, board.Columns[2]);
        // Long enough for the other page's move to reach this one.
        await Task.Delay(2000);
        await page.DropAsync();

        await page.AssertInColumnAsync(card, board.Columns[1]);
        await AssertNothingWentWrongAsync(page);
        await AssertNothingWentWrongAsync(other);
        // The last drop wins.
        Assert.That((await board.SavedCardsAsync())[1], Does.Contain(card));
    }

    [Test]
    public async Task Board_WhileACardIsDragged_IsMarkedAsSorting()
    {
        var board = await CreateBoardAsync();
        var page = await OpenAsync(board);
        var card = (await page.CardsAsync(board.Columns[0]))[0];

        // The style that keeps long columns smooth only applies while it is.
        Assert.That(await page.IsSortingAsync(), Is.False);
        await page.PickUpAsync(card, board.Columns[1]);
        Assert.That(await page.IsSortingAsync(), Is.True);
        await page.DropAsync();
        Assert.That(await page.IsSortingAsync(), Is.False);
    }
}
