namespace Ticky.E2E;

/// <summary>
/// Creating cards with the form at the bottom of a column. Pressing Enter sends the key and the text it types to the
/// server as separate events, and only a browser sends both.
/// </summary>
public class NewCardTest : BrowserTest
{
    private static string Column(int column) => $".board-column[id='{column}']";

    private static ILocator TextOf(BoardPage page, int column) => page.Page.Locator($"{Column(column)} .new-card-form textarea");

    private static async Task<ILocator> OpenFormAsync(BoardPage page, int column)
    {
        await page.Page.Locator($"{Column(column)} [title='New card']").ClickAsync();

        var text = TextOf(page, column);
        await text.WaitForAsync();
        return text;
    }

    /// <summary>Waits until the column shows a card with this name.</summary>
    private static Task WaitForCardAsync(BoardPage page, int column, string name) =>
        page.Page.Locator($"#column_{column} > .task-card", new() { HasText = name }).First.WaitForAsync();

    /// <summary>Asserts that the form stays empty, also once whatever the server still had to do is through.</summary>
    private static async Task AssertStaysEmptyAsync(ILocator text, string message)
    {
        await Assertions.Expect(text).ToHaveValueAsync(string.Empty);
        await Task.Delay(1000);
        Assert.That(await text.InputValueAsync(), Is.Empty, message);
    }

    [Test]
    public async Task Form_AfterEnterCreatesACard_IsEmpty([Values(0, 150)] int delay)
    {
        var board = await CreateBoardAsync(columns: 1, cards: 0);
        using var connection = new SlowConnection(App.Port, TimeSpan.FromMilliseconds(delay));
        var page = await OpenAsync(board, connection);
        var column = board.Columns[0];
        var text = await OpenFormAsync(page, column);

        for (var card = 1; card <= 3; card++)
        {
            await text.PressSequentiallyAsync($"Card {card}");
            await text.PressAsync("Enter");

            await WaitForCardAsync(page, column, $"Card {card}");
            await AssertStaysEmptyAsync(text, $"Card {card}'s text is still in the form.");
        }

        Assert.That((await board.SavedCardsAsync())[0], Has.Length.EqualTo(3));
        Assert.That(page.Errors, Is.Empty);
    }

    [Test]
    public async Task Form_AfterTheCreateButton_IsEmpty()
    {
        var board = await CreateBoardAsync(columns: 1, cards: 0);
        var page = await OpenAsync(board);
        var column = board.Columns[0];
        var text = await OpenFormAsync(page, column);

        await text.PressSequentiallyAsync("Clicked");
        await page.Page.Locator($"{Column(column)} .new-card-form button", new() { HasText = "Create" }).ClickAsync();

        await WaitForCardAsync(page, column, "Clicked");
        await AssertStaysEmptyAsync(text, "The card's text is still in the form.");
        Assert.That(page.Errors, Is.Empty);
    }

    [Test]
    public async Task Form_WhileTheCardIsBeingSaved_TakesTheNextCard()
    {
        var board = await CreateBoardAsync(columns: 1, cards: 0);
        var page = await OpenAsync(board);
        var column = board.Columns[0];
        var text = await OpenFormAsync(page, column);

        await text.PressSequentiallyAsync("First");

        await using (await App.HoldBackCardChangesAsync())
        {
            await text.PressAsync("Enter");
            await AssertStaysEmptyAsync(text, "The first card's text is still in the form while it's being saved.");

            await text.PressSequentiallyAsync("Second");
            await Task.Delay(500);
            Assert.That(await text.InputValueAsync(), Is.EqualTo("Second"), "The next card doesn't start from an empty form.");
            Assert.That(await page.CardsAsync(column), Is.Empty, "The first card was saved too soon for this test.");
        }

        await WaitForCardAsync(page, column, "First");
        Assert.That(await text.InputValueAsync(), Is.EqualTo("Second"), "The next card was lost once the first was saved.");

        await text.PressAsync("Enter");
        await WaitForCardAsync(page, column, "Second");
        await AssertStaysEmptyAsync(text, "The second card's text is still in the form.");
        Assert.That((await board.SavedCardsAsync())[0], Has.Length.EqualTo(2));
        Assert.That(page.Errors, Is.Empty);
    }
}
