using System.Text.Json;

namespace Ticky.E2E;

/// <summary>A board made for one test, through the API.</summary>
public sealed class TestBoard
{
    private readonly IAPIRequestContext _api;
    private readonly string _baseUrl;

    public int Id { get; private set; }

    public List<int> Columns { get; } = [];

    private TestBoard(IAPIRequestContext api, string baseUrl)
    {
        _api = api;
        _baseUrl = baseUrl;
    }

    /// <param name="api">Makes requests as the user whose board it is.</param>
    /// <param name="baseUrl">Where the app runs.</param>
    /// <param name="columns">How many columns the board has.</param>
    /// <param name="cards">How many cards each column has.</param>
    public static async Task<TestBoard> CreateAsync(IAPIRequestContext api, string baseUrl, int columns, int cards)
    {
        var board = new TestBoard(api, baseUrl);
        var project = await board.SendAsync("POST", "/projects", new { name = "Drag and drop" });
        board.Id = IdOf(await board.SendAsync("POST", $"/projects/{IdOf(project)}/boards", new { name = "Board", code = "TST" }));

        for (var column = 1; column <= columns; column++)
        {
            var id = IdOf(await board.SendAsync("POST", $"/boards/{board.Id}/columns", new { name = $"Column {column}" }));
            board.Columns.Add(id);

            for (var card = 1; card <= cards; card++)
                await board.SendAsync("POST", "/cards", new { columnId = id, name = $"Card {card} of column {column}" });
        }

        return board;
    }

    public Task SetColumnLimitAsync(int column, int limit) => SendAsync("PATCH", $"/columns/{column}", new { maxCards = limit });

    public Task RenameColumnAsync(int column, string name) => SendAsync("PATCH", $"/columns/{column}", new { name });

    public Task AddSubtaskAsync(int card, string text) => SendAsync("POST", $"/cards/{card}/subtasks", new { text });

    public Task DeleteCardAsync(int card) => SendAsync("DELETE", $"/cards/{card}");

    /// <summary>The ids of the cards as they're saved, by column and from top to bottom.</summary>
    public async Task<int[][]> SavedCardsAsync()
    {
        var cards = (await SendAsync("GET", $"/boards/{Id}/cards")).EnumerateArray().ToList();

        return Columns
            .Select(column => cards
                .Where(x => x.GetProperty("columnId").GetInt32() == column)
                .OrderBy(x => x.GetProperty("index").GetInt32())
                .Select(IdOf)
                .ToArray())
            .ToArray();
    }

    private async Task<JsonElement> SendAsync(string method, string path, object? body = null)
    {
        var response = await _api.FetchAsync($"{_baseUrl}/api/v1{path}", new() { Method = method, DataObject = body });
        var text = await response.TextAsync();
        Assert.That(response.Ok, Is.True, $"{method} {path}: {response.Status} {text}");

        // E.g. a deletion's 204.
        if (text.Length == 0)
            return default;

        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static int IdOf(JsonElement element) => element.GetProperty("id").GetInt32();
}
