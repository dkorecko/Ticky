using NUnit.Framework.Interfaces;
using Ticky.Base;

namespace Ticky.E2E;

/// <summary>Runs the app once for a test class, with a browser signed in as the admin (unless <see cref="FirstRun"/>).</summary>
public abstract class BrowserTest
{
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;

    protected TickyApp App { get; private set; } = null!;

    protected IBrowserContext Context { get; private set; } = null!;

    protected string BaseUrl { get; private set; } = null!;

    private readonly List<IBrowserContext> _otherContexts = [];

    /// <summary>
    /// Starts the app as a new instance is, with an admin who still has to choose their own credentials, and leaves
    /// <see cref="Context"/> signed out.
    /// </summary>
    protected virtual bool FirstRun => false;

    /// <summary>Runs before the app starts, and returns the environment variables to start it with.</summary>
    protected virtual Task<IReadOnlyDictionary<string, string>?> PrepareAsync() =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        App = await TickyApp.StartAsync(FirstRun, await PrepareAsync());
        BaseUrl = $"http://127.0.0.1:{App.Port}";
        _playwright = await Playwright.CreateAsync();
        // The installed Chrome, so that no browser has to be downloaded.
        _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = "chrome" });
        Context = await _browser.NewContextAsync(new() { ViewportSize = new() { Width = 1500, Height = 900 } });

        if (FirstRun)
            return;

        var page = await SignInAsync(Context, Constants.Defaults.ADMIN_EMAIL, Constants.Defaults.ADMIN_PASSWORD);
        await page.WaitForURLAsync(url => !url.Contains("/auth/"));
        await page.CloseAsync();
    }

    /// <summary>A browser of its own, which shares no sign-in with <see cref="Context"/>. Closed after the test.</summary>
    protected async Task<IBrowserContext> NewContextAsync()
    {
        var context = await _browser.NewContextAsync(new() { ViewportSize = new() { Width = 1500, Height = 900 } });
        _otherContexts.Add(context);
        return context;
    }

    /// <summary>
    /// Opens a page of the app and waits until it's connected. Until then it's only prerendered, and what's clicked or
    /// typed is lost.
    /// </summary>
    protected async Task<IPage> OpenPageAsync(IBrowserContext context, string path)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(BaseUrl + path);
        await WaitUntilInteractiveAsync(page);
        return page;
    }

    protected static Task WaitUntilInteractiveAsync(IPage page) => page.Locator(".full-screen[data-interactive]").WaitForAsync();

    /// <summary>Sends the sign-in form in a new page and returns it, wherever the app sent it.</summary>
    protected async Task<IPage> SignInAsync(IBrowserContext context, string signInName, string password)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/auth/login");

        // With OIDC, the password form may be tucked away.
        var reveal = page.GetByText("Sign in with a password instead");

        if (await reveal.IsVisibleAsync())
            await reveal.ClickAsync();

        await page.FillAsync("[name='Input.UserName']", signInName);
        await page.FillAsync("[name='Input.Password']", password);
        await page.ClickAsync("#password-sign-in button[type=submit]");
        await page.WaitForLoadStateAsync();
        return page;
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (_browser is not null)
            await _browser.CloseAsync();

        _playwright?.Dispose();

        if (App is not null)
            await App.DisposeAsync();
    }

    [TearDown]
    public async Task CleanUpAsync()
    {
        var failed = TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed;

        if (failed)
            foreach (var page in _otherContexts.Prepend(Context).SelectMany(x => x.Pages))
                TestContext.Out.WriteLine($"Open page: {page.Url}");

        foreach (var page in Context.Pages.ToList())
            await page.CloseAsync();

        foreach (var context in _otherContexts)
            await context.CloseAsync();

        _otherContexts.Clear();

        if (failed)
            TestContext.Out.WriteLine(App.Output);
    }

    protected Task<TestBoard> CreateBoardAsync(int columns = 3, int cards = 4) =>
        TestBoard.CreateAsync(Context.APIRequest, BaseUrl, columns, cards);

    protected Task<BoardPage> OpenAsync(TestBoard board) => BoardPage.OpenAsync(Context, BaseUrl, board);

    /// <summary>Opens the board through a connection that delays everything.</summary>
    protected Task<BoardPage> OpenAsync(TestBoard board, SlowConnection connection) =>
        BoardPage.OpenAsync(Context, $"http://127.0.0.1:{connection.Port}", board);
}
