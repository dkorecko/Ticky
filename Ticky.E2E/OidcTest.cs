using Ticky.Base;
using static Microsoft.Playwright.Assertions;
using static Ticky.E2E.AccountForms;

namespace Ticky.E2E;

/// <summary>The app with an OIDC provider, which <see cref="Provider"/> stands in for.</summary>
public abstract class OidcBrowserTest : BrowserTest
{
    protected const string PROVIDER_BUTTON = "Sign in with Test ID";

    protected FakeOidcProvider Provider { get; private set; } = null!;

    /// <summary>Settings to start the app with, on top of the provider's.</summary>
    protected virtual Dictionary<string, string> ExtraSettings => [];

    protected override async Task<IReadOnlyDictionary<string, string>?> PrepareAsync()
    {
        Provider = await FakeOidcProvider.StartAsync();
        var settings = Provider.Settings;

        foreach (var (name, value) in ExtraSettings)
            settings[name] = value;

        return settings;
    }

    [OneTimeTearDown]
    public async Task StopProviderAsync()
    {
        if (Provider is not null)
            await Provider.DisposeAsync();
    }

    /// <summary>Opens the sign-in page in a browser of its own and signs in as <paramref name="person"/>.</summary>
    /// <param name="start">Where to go first: the sign-in page, or a page that sends there.</param>
    protected async Task<IPage> SignInThroughProviderAsync(
        FakeOidcProvider.Person? person,
        IBrowserContext? context = null,
        string start = "/auth/login"
    )
    {
        Provider.NextPerson = person;
        var page = await (context ?? await NewContextAsync()).NewPageAsync();
        await page.GotoAsync(BaseUrl + start);
        await page.WaitForURLAsync(url => url.Contains("/auth/login"));
        var signInPage = page.Url;
        await page.GetByRole(AriaRole.Button, new() { Name = PROVIDER_BUTTON }).ClickAsync();
        // Back from the provider, wherever Ticky sent it.
        await page.WaitForURLAsync(url => url.StartsWith(BaseUrl) && url != signInPage);
        return page;
    }

    protected async Task OpenCredentialsAsync(IPage page)
    {
        await page.GotoAsync(BaseUrl + SETTINGS_PATH);
        await WaitUntilInteractiveAsync(page);
    }

    protected static ILocator ExternalError(IPage page) => page.GetByRole(AriaRole.Alert);

    protected static ILocator Notification(IPage page) => page.GetByRole(AriaRole.Status);

    protected static ILocator LinkButton(IPage page) => page.GetByRole(AriaRole.Button, new() { Name = "Link Test ID", Exact = true });

    /// <summary>A browser of its own, signed in with the password of the seeded test user.</summary>
    protected async Task<IPage> OpenSettingsAsTestUserAsync()
    {
        var page = await SignInAsync(await NewContextAsync(), TEST_USER, TEST_PASSWORD);
        await page.WaitForURLAsync(url => !url.Contains("/auth/"));
        await OpenCredentialsAsync(page);
        return page;
    }

    // Seeded along with the admin in Debug builds.
    protected const string TEST_USER = "user@ticky.com";
    protected const string TEST_PASSWORD = "abc123";
}

public class OidcTest : OidcBrowserTest
{
    private const string PASSWORD = "olivia-pass-1";

    [Test]
    public async Task NewPerson_SigningInThroughTheProvider_GetsAnAccountThatCanAlsoHaveAPassword()
    {
        var olivia = new FakeOidcProvider.Person("olivia-1", "Olivia Ortiz", "olivia", "olivia@test.com");

        var page = await SignInThroughProviderAsync(olivia);
        Assert.That(page.Url, Does.Not.Contain("/auth/"), "The new account wasn't signed in.");

        // Signing in again finds the same account, rather than making another.
        await page.GotoAsync($"{BaseUrl}{Constants.Mappings.LOGOUT_PATH}");
        page = await SignInThroughProviderAsync(olivia, page.Context);
        await OpenCredentialsAsync(page);

        var main = page.Locator("main");
        await Expect(main).ToContainTextAsync("You can sign in with olivia.");
        await Expect(main).ToContainTextAsync("Your address is olivia@test.com.");
        await Expect(main).ToContainTextAsync("You sign in with Test ID. To unlink it, set a password below first.");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Unlink Test ID" })).ToBeDisabledAsync();

        // Without a password, no form asks for the current one, and the sign-in itself vouches for changes.
        await Expect(page.GetByPlaceholder("Current password", new() { Exact = true })).ToHaveCountAsync(0);
        var userNameForm = Form(page, "Save username");
        await UserName(userNameForm).FillAsync("olivia.o");
        await SaveAsync(userNameForm);
        await Expect(main).ToContainTextAsync("You can sign in with olivia.o.");

        var form = Form(page, "Set password");
        await form.GetByPlaceholder("New password", new() { Exact = true }).FillAsync(PASSWORD);
        await form.GetByPlaceholder("Repeat new password", new() { Exact = true }).FillAsync(PASSWORD);
        await SaveAsync(form);
        await page.WaitForURLAsync(url => url.Contains("/auth/login"));

        var signedIn = await SignInAsync(page.Context, "olivia.o", PASSWORD);
        await signedIn.WaitForURLAsync(url => !url.Contains("/auth/"));
        await OpenCredentialsAsync(signedIn);

        await Expect(CurrentPassword(Form(signedIn, "Save username"))).ToBeVisibleAsync();
        await signedIn.GetByRole(AriaRole.Button, new() { Name = "Unlink Test ID" }).ClickAsync();
        await Expect(signedIn.GetByRole(AriaRole.Status)).ToContainTextAsync("Test ID was unlinked.");
        await Expect(signedIn.GetByRole(AriaRole.Button, new() { Name = "Link Test ID" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task ExistingAccount_LinkedInItsSettings_SignsInThroughTheProvider()
    {
        var admin = new FakeOidcProvider.Person("admin-1", "Someone Else", "someone", Constants.Defaults.ADMIN_EMAIL);

        // The same verified address doesn't hand the account over, nor make a second one.
        var refused = await SignInThroughProviderAsync(admin);
        await Expect(ExternalError(refused)).ToContainTextAsync("An account already has the e-mail address of your Test ID account.");

        var settings = await OpenPageAsync(Context, SETTINGS_PATH);
        await settings.GetByRole(AriaRole.Button, new() { Name = "Link Test ID" }).ClickAsync();
        await settings.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await Expect(settings.GetByRole(AriaRole.Status)).ToContainTextAsync("Your Test ID account is linked.");
        await Expect(settings.GetByRole(AriaRole.Button, new() { Name = "Unlink Test ID" })).ToBeEnabledAsync();

        var page = await SignInThroughProviderAsync(admin, refused.Context);
        await OpenCredentialsAsync(page);
        await Expect(page.Locator("main")).ToContainTextAsync($"Your address is {Constants.Defaults.ADMIN_EMAIL}.");
        await Expect(page.Locator("main")).ToContainTextAsync("Your account is linked, so you can sign in with Test ID.");

        // The admin has a password, so they can unlink it again.
        await settings.GetByRole(AriaRole.Button, new() { Name = "Unlink Test ID" }).ClickAsync();
        await Expect(settings.GetByRole(AriaRole.Button, new() { Name = "Link Test ID" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task SignIn_CancelledAtTheProvider_ReturnsToTheSignInPageWithAMessage()
    {
        var page = await SignInThroughProviderAsync(null);

        await Expect(ExternalError(page)).ToHaveTextAsync("Signing in with Test ID didn't work. Please try again.");
        await Expect(page.Locator("#password-sign-in")).ToBeVisibleAsync();
    }

    [Test]
    public async Task NewPerson_WithAnUnverifiedAddress_GetsAnAccountWithoutIt()
    {
        var page = await SignInThroughProviderAsync(new("uma-1", "Uma Unverified", "uma", "uma@test.com", EmailVerified: false));
        await OpenCredentialsAsync(page);

        await Expect(page.Locator("main")).ToContainTextAsync("You can sign in with uma.");
        await Expect(page.Locator("main")).ToContainTextAsync("You don't have an email address");
    }

    [Test]
    public async Task SignIn_StartedFromAPage_ReturnsToIt_ButNeverToAnotherSite()
    {
        var person = new FakeOidcProvider.Person("rita-1", "Rita Return", "rita", "rita@test.com");

        var page = await SignInThroughProviderAsync(person, start: SETTINGS_PATH);
        await page.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));

        var elsewhere = await SignInThroughProviderAsync(person, start: "/auth/login?returnUrl=https%3A%2F%2Fexample.com%2F");
        Assert.That(elsewhere.Url, Is.EqualTo($"{BaseUrl}/"));
    }

    [Test]
    public async Task LockedAccount_IsRefusedThroughTheProviderToo()
    {
        var person = new FakeOidcProvider.Person("lena-1", "Lena Locked", "lena", "lena@test.com");
        await SignInThroughProviderAsync(person);

        // Failed passwords count against an account even without one, and lock it.
        var context = await NewContextAsync();

        for (var i = 0; i < 5; i++)
            await (await SignInAsync(context, "lena", "wrong-password")).CloseAsync();

        var page = await SignInThroughProviderAsync(person, context);
        await Expect(ExternalError(page)).ToHaveTextAsync("This account is locked for a while after too many failed sign-in attempts.");
    }

    [Test]
    public async Task Link_CancelledAtTheProvider_ReturnsToTheSettingsWithAMessage()
    {
        var settings = await OpenSettingsAsTestUserAsync();
        Provider.NextPerson = null;

        await LinkButton(settings).ClickAsync();

        await settings.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await Expect(Notification(settings)).ToContainTextAsync("Linking Test ID didn't work. Please try again.");
        await Expect(LinkButton(settings)).ToBeVisibleAsync();
    }

    [Test]
    public async Task Link_ToALoginAnotherAccountHas_IsRefused()
    {
        var person = new FakeOidcProvider.Person("tom-1", "Tom Taken", "tom", "tom@test.com");
        await SignInThroughProviderAsync(person);

        var settings = await OpenSettingsAsTestUserAsync();
        Provider.NextPerson = person;
        await LinkButton(settings).ClickAsync();

        await settings.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await Expect(Notification(settings)).ToContainTextAsync("This Test ID account is already linked to another Ticky account.");
        await Expect(LinkButton(settings)).ToBeVisibleAsync();
    }

    [Test]
    public async Task Link_FinishedAfterSwitchingAccounts_IsRefused()
    {
        var settings = await OpenSettingsAsTestUserAsync();
        Provider.NextPerson = new("sam-1", "Sam Switch", "sam", "sam@test.com");

        // The provider waits before sending the browser back, while it signs in to another account.
        Provider.PauseNextReturn = true;
        await LinkButton(settings).ClickAsync();
        var url = await settings.Locator("#continue").GetAttributeAsync("href");

        var admin = await SignInAsync(settings.Context, Constants.Defaults.ADMIN_EMAIL, Constants.Defaults.ADMIN_PASSWORD);
        await admin.WaitForURLAsync(u => !u.Contains("/auth/"));
        await admin.GotoAsync(url!);

        await admin.WaitForURLAsync(u => u.EndsWith(SETTINGS_PATH));
        await Expect(Notification(admin)).ToContainTextAsync("Linking Test ID didn't work. Please try again.");
        await Expect(LinkButton(admin)).ToBeVisibleAsync();
    }

    [Test]
    public async Task Requests_WithoutTheFormsToken_AreRefused()
    {
        // A page on another site could otherwise link its own login to the signed-in user's account.
        var authorizations = Provider.Authorizations;

        foreach (var handler in new[] { "Link", "SignIn" })
        {
            var response = await Context.APIRequest.PostAsync($"{BaseUrl}/auth/external?handler={handler}", new() { MaxRedirects = 0 });
            Assert.That(response.Status, Is.EqualTo(400), handler);
        }

        Assert.That(Provider.Authorizations, Is.EqualTo(authorizations), "A request without the token reached the provider.");
    }
}

/// <summary>A provider that can't be reached, as while it's down.</summary>
public class OidcUnreachableTest : OidcBrowserTest
{
    // Nothing listens there.
    protected override Dictionary<string, string> ExtraSettings => new() { ["OIDC_AUTHORITY"] = "http://127.0.0.1:1" };

    [Test]
    public async Task SignInAndLink_WhileTheProviderIsDown_ShowAMessageInsteadOfAnErrorPage()
    {
        var page = await SignInThroughProviderAsync(new("x-1", "X", "x", null));
        await Expect(ExternalError(page)).ToHaveTextAsync("Signing in with Test ID didn't work. Please try again.");

        var settings = await OpenPageAsync(Context, SETTINGS_PATH);
        await LinkButton(settings).ClickAsync();
        await settings.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await Expect(Notification(settings)).ToContainTextAsync("Linking Test ID didn't work. Please try again.");
    }
}

/// <summary>A provider that only signs in to linked accounts, with the password form tucked away.</summary>
public class OidcLinkedOnlyTest : OidcBrowserTest
{
    protected override Dictionary<string, string> ExtraSettings =>
        new() { ["OIDC_CREATE_ACCOUNTS"] = "false", ["OIDC_HIDE_PASSWORD_SIGN_IN"] = "true" };

    [Test]
    public async Task UnknownPerson_IsTurnedAway_AndCanStillUseThePasswordForm()
    {
        var page = await SignInThroughProviderAsync(new("stranger-1", "Stranger", "stranger", "stranger@test.com"));

        await Expect(ExternalError(page)).ToContainTextAsync("No account is linked to your Test ID account.");
        await Expect(page.Locator("#password-sign-in")).ToBeHiddenAsync();

        await page.GetByText("Sign in with a password instead").ClickAsync();
        await Expect(page.Locator("[name='Input.UserName']")).ToBeFocusedAsync();

        // A refused password keeps the form open with its message.
        var refused = await SignInAsync(page.Context, "stranger", "wrong-password");
        await Expect(SignInError(refused)).ToHaveTextAsync(UNKNOWN_SIGN_IN);
        await Expect(refused.Locator("#password-sign-in")).ToBeVisibleAsync();
    }
}
