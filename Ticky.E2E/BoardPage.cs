namespace Ticky.E2E;

/// <summary>A board open in a browser tab, with its cards dragged by the mouse like a user would.</summary>
public sealed class BoardPage
{
    /// <summary>Sortable's clone of the dragged card, which follows the mouse.</summary>
    private const string DRAGGED_CLONE = "sortable-fallback";

    // Records what a user would notice while dragging: the card disappearing from under the mouse, and every place a
    // card is seen in from frame to frame.
    private const string RECORDER = $$"""
        (() => {
            const cards = id => [...document.querySelectorAll('.task-card')]
                .filter(x => x.id === id && !x.classList.contains('{{DRAGGED_CLONE}}'));
            const recorder = window.recorder = { pickUps: 0, lost: [], seen: [], watched: null };
            let pressed = null;
            let held = null;

            addEventListener('pointerdown', event => pressed = event.target.closest?.('.task-card'), true);
            addEventListener('pointerup', () => pressed = held = null, true);

            new MutationObserver(records => {
                for (const record of records)
                    for (const node of record.addedNodes)
                        if (node.classList?.contains('{{DRAGGED_CLONE}}')) {
                            recorder.pickUps++;
                            held = pressed;
                        }

                // Whether it was removed itself, or along with the column it was in.
                if (held && !held.isConnected) {
                    recorder.lost.push(held.id);
                    held = null;
                }
            }).observe(document, { childList: true, subtree: true });

            recorder.watch = id => {
                recorder.watched = id;
                recorder.seen = [];
            };

            const eachFrame = () => {
                if (recorder.watched) {
                    const place = cards(recorder.watched)
                        .map(x => x.parentElement.id + (x.checkVisibility({ visibilityProperty: true }) ? '' : ' hidden'))
                        .join(' and ') || 'nowhere';

                    if (recorder.seen.at(-1) !== place)
                        recorder.seen.push(place);
                }

                requestAnimationFrame(eachFrame);
            };
            requestAnimationFrame(eachFrame);
        })();
        """;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TestBoard _board;

    public IPage Page { get; }

    /// <summary>The errors the page's scripts ran into.</summary>
    public List<string> Errors { get; } = [];

    private BoardPage(IPage page, TestBoard board)
    {
        Page = page;
        _board = board;
        page.PageError += (_, error) => Errors.Add(error);
    }

    public static async Task<BoardPage> OpenAsync(IBrowserContext context, string baseUrl, TestBoard board)
    {
        var opened = new BoardPage(await context.NewPageAsync(), board);

        await opened.Page.AddInitScriptAsync(RECORDER);
        await opened.Page.GotoAsync($"{baseUrl}/boards/{board.Id}");
        // Nothing can be dragged until Sortable has been set up.
        await opened.Page.WaitForFunctionAsync(
            """
            count => {
                const lists = [...document.querySelectorAll('[id^=column_]')];
                return lists.length === count && lists.every(x => Object.keys(x).some(key => key.startsWith('Sortable')));
            }
            """,
            board.Columns.Count
        );

        return opened;
    }

    // These have no timeout of their own, and a page that's frozen never answers.
    private Task<T> EvaluateAsync<T>(string script, object? argument = null) => Page.EvaluateAsync<T>(script, argument).WaitAsync(Timeout);

    private Task EvaluateAsync(string script, object? argument = null) => Page.EvaluateAsync(script, argument).WaitAsync(Timeout);

    private static string List(int column) => $"#column_{column}";

    // The ids of cards are numbers, which "#id" doesn't accept.
    private static string Card(int card) => $".task-card[id='{card}']:not(.{DRAGGED_CLONE})";

    /// <summary>Where an element is, as x, y and height.</summary>
    private async Task<(float X, float Y, float Height)> BoxAsync(string selector)
    {
        // Not a locator's bounding box: the board may replace the element between finding and measuring it.
        var box = await EvaluateAsync<float[]?>(
            """
            selector => {
                const box = document.querySelector(selector)?.getBoundingClientRect();
                return box ? [box.x, box.y, box.height] : null;
            }
            """,
            selector
        );

        Assert.That(box, Is.Not.Null, $"{selector} isn't shown.");
        return (box![0], box[1], box[2]);
    }

    /// <summary>The ids of the cards a column shows, from top to bottom.</summary>
    public async Task<int[]> CardsAsync(int column)
    {
        var ids = await EvaluateAsync<string[]>(
            "selector => [...document.querySelectorAll(selector)].map(x => x.id)",
            $"{List(column)} > .task-card:not(.{DRAGGED_CLONE})"
        );

        return ids.Select(int.Parse).ToArray();
    }

    /// <summary>Asserts that the card is shown in this column, and nowhere else.</summary>
    public async Task AssertInColumnAsync(int card, int column, string? message = null) =>
        Assert.That(await ColumnsOfAsync(card), Is.EqualTo(new[] { List(column) }), message);

    /// <summary>Like <see cref="AssertInColumnAsync"/>, once something that takes a moment is through.</summary>
    public Task WaitUntilInColumnAsync(int card, int column) =>
        WaitUntilEqualAsync(
            async () => (string.Join(", ", await ColumnsOfAsync(card)), List(column)),
            "The card isn't shown where it should be."
        );

    private Task<string[]> ColumnsOfAsync(int card) =>
        EvaluateAsync<string[]>("selector => [...document.querySelectorAll(selector)].map(x => '#' + x.parentElement.id)", Card(card));

    /// <summary>Picks up a card and holds it over the column.</summary>
    /// <param name="card">The card to pick up.</param>
    /// <param name="column">The column to take it to.</param>
    /// <param name="position">Which of the column's cards to hold it over, or the last one if there are fewer.</param>
    /// <param name="lower">Whether to hold it over the lower part of that card.</param>
    /// <param name="stepDuration">How long each of the 10 steps takes there, in milliseconds. By default, like someone in a hurry.</param>
    /// <param name="grip">A selector for the part of the card to press, such as its title. By default, a spot near its left edge.</param>
    public async Task PickUpAsync(int card, int column, int position = 0, bool lower = true, int stepDuration = 12, string? grip = null)
    {
        // A card that was just dropped glides there. Too far away, it has left the spot by the time it's pressed.
        await Page.WaitForFunctionAsync(
            """
            selector => {
                const card = document.querySelector(selector);
                const offset = card && new DOMMatrix(getComputedStyle(card).transform);
                return offset && Math.hypot(offset.e, offset.f) < 40;
            }
            """,
            Card(card)
        );

        var from = await BoxAsync(Card(card));
        var others = (await CardsAsync(column)).Where(x => x != card).ToArray();
        var over = await BoxAsync(others.Length == 0 ? List(column) : Card(others[Math.Min(position, others.Length - 1)]));

        var (startX, startY) = (from.X + 60, from.Y + from.Height / 2);
        if (grip is not null)
        {
            var part = await BoxAsync($"{Card(card)} {grip}");
            (startX, startY) = (part.X + 10, part.Y + part.Height / 2);
        }
        var (endX, endY) = (over.X + 60, over.Y + over.Height * (lower ? 0.7f : 0.3f));

        await Page.Mouse.MoveAsync(startX, startY).WaitAsync(Timeout);
        await Page.Mouse.DownAsync().WaitAsync(Timeout);

        for (var step = 1; step <= 10; step++)
        {
            await Page.Mouse.MoveAsync(startX + (endX - startX) * step / 10, startY + (endY - startY) * step / 10).WaitAsync(Timeout);
            await Task.Delay(stepDuration);
        }

        await Task.Delay(120);
    }

    public Task DropAsync() => Page.Mouse.UpAsync().WaitAsync(Timeout);

    /// <inheritdoc cref="PickUpAsync"/>
    /// <summary>Drags a card to the column.</summary>
    public async Task DragAsync(int card, int column, int position = 0, bool lower = true, int stepDuration = 12, string? grip = null)
    {
        await PickUpAsync(card, column, position, lower, stepDuration, grip);
        await DropAsync();
    }

    /// <summary>How many times a card was picked up.</summary>
    public Task<int> PickUpsAsync() => EvaluateAsync<int>("() => recorder.pickUps");

    /// <summary>The cards that disappeared while they were being dragged.</summary>
    public Task<string[]> LostCardsAsync() => EvaluateAsync<string[]>("() => recorder.lost");

    /// <summary>Starts recording where the card is shown.</summary>
    public Task WatchAsync(int card) => EvaluateAsync("id => recorder.watch(id)", card.ToString());

    /// <summary>Everywhere the watched card was shown, one entry per change.</summary>
    public Task<string[]> SeenAsync() => EvaluateAsync<string[]>("() => recorder.seen");

    public Task<bool> IsSortingAsync() => EvaluateAsync<bool>("() => document.body.classList.contains('sorting')");

    /// <summary>Waits until every column shows the cards that are saved, in the same order.</summary>
    public Task AssertMatchesServerAsync() =>
        WaitUntilEqualAsync(
            async () =>
            {
                var shown = new List<int[]>();

                foreach (var column in _board.Columns)
                    shown.Add(await CardsAsync(column));

                return (Describe(shown), Describe(await _board.SavedCardsAsync()));
            },
            "The board doesn't show the cards as they're saved."
        );

    private static async Task WaitUntilEqualAsync(Func<Task<(string Actual, string Expected)>> read, string message)
    {
        var (actual, expected) = await read();

        for (var attempt = 0; attempt < 50 && actual != expected; attempt++)
        {
            await Task.Delay(200);
            (actual, expected) = await read();
        }

        Assert.That(actual, Is.EqualTo(expected), message);
    }

    private static string Describe(IEnumerable<int[]> columns) => string.Join(" | ", columns.Select(x => string.Join(' ', x)));
}
