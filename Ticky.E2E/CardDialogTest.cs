namespace Ticky.E2E;

/// <summary>A card open in its dialog while the same card is changed on another page or through the API.</summary>
public class CardDialogTest : BrowserTest
{
    private const string DIALOG = "[role=dialog][data-active=True]";

    private static async Task<int> OpenFirstCardAsync(BoardPage page, TestBoard board)
    {
        var card = (await page.CardsAsync(board.Columns[0]))[0];
        await page.Page.ClickAsync($".task-card[id='{card}']");
        await page.Page.Locator(DIALOG).WaitForAsync();

        return card;
    }

    private static ILocator Subtask(BoardPage page, string text) =>
        page.Page.Locator($"{DIALOG} label[for^=subtask_checkbox_]", new() { HasText = text });

    [Test]
    public async Task Subtask_AddedOnAnotherPage_ShowsInTheOpenCard()
    {
        var board = await CreateBoardAsync(columns: 1, cards: 1);
        var page = await OpenAsync(board);
        var other = await OpenAsync(board);
        await OpenFirstCardAsync(page, board);
        await OpenFirstCardAsync(other, board);

        await other.Page.ClickAsync($"{DIALOG} button[title='Add subtask']");
        await other.Page.FillAsync("input[placeholder='What needs to be done?']", "Added on the other page");
        await other.Page.ClickAsync("form button[type=submit]:has-text('Add')");
        await Subtask(other, "Added on the other page").WaitForAsync();

        await Subtask(page, "Added on the other page").WaitForAsync(new() { Timeout = 10_000 });
        Assert.That(page.Errors, Is.Empty);
    }

    [Test]
    public async Task Subtask_AddedThroughTheApi_ShowsInTheOpenCard()
    {
        var board = await CreateBoardAsync(columns: 1, cards: 1);
        var page = await OpenAsync(board);
        var card = await OpenFirstCardAsync(page, board);

        await board.AddSubtaskAsync(card, "Added through the API");

        await Subtask(page, "Added through the API").WaitForAsync(new() { Timeout = 10_000 });
        Assert.That(page.Errors, Is.Empty);
    }

    [Test]
    public async Task Card_DeletedWhileOpen_ClosesItsDialog()
    {
        var board = await CreateBoardAsync(columns: 1, cards: 1);
        var page = await OpenAsync(board);
        var card = await OpenFirstCardAsync(page, board);

        await board.DeleteCardAsync(card);

        await page.Page.Locator(DIALOG).WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 10_000 });
        Assert.That(page.Errors, Is.Empty);
    }
}
