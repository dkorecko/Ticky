using Ticky.Base;
using static Microsoft.Playwright.Assertions;
using static Ticky.E2E.AccountForms;

namespace Ticky.E2E;

/// <summary>
/// Signing in with a username or an e-mail address, and changing them. The rules are pinned by the unit tests; these
/// pin the forms in between, which send empty fields as "" and show the service's errors.
/// </summary>
public class AccountTest : BrowserTest
{
    private const string PASSWORD = "first-pass-1";
    private const string NEW_PASSWORD = "second-pass-2";

    /// <summary>Adds the user in the admin panel, as the admin, and returns that page.</summary>
    private async Task<IPage> AddUserAsync(string displayName, string userName, string email)
    {
        var page = await OpenPageAsync(Context, "/admin");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create a user" }).ClickAsync();

        var dialog = page.Locator(".devity-dialog-panel", new() { HasText = "Add user" });
        var name = dialog.GetByPlaceholder("John Doe", new() { Exact = true });
        // The dialog focuses the name a moment after it opens. Typed any earlier, a later field's text lands in the name.
        await Expect(name).ToBeFocusedAsync();
        await name.FillAsync(displayName);
        await dialog.GetByPlaceholder("jdoe", new() { Exact = true }).FillAsync(userName);
        await dialog.GetByPlaceholder("sample@email.com", new() { Exact = true }).FillAsync(email);
        await dialog.GetByPlaceholder("Password", new() { Exact = true }).FillAsync(PASSWORD);
        await dialog.GetByPlaceholder("Repeat password", new() { Exact = true }).FillAsync(PASSWORD);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();

        // The first user is added while the app is still cold.
        await Expect(UserCard(page, displayName)).ToBeVisibleAsync(new() { Timeout = 10_000 });
        return page;
    }

    private static ILocator UserCard(IPage page, string displayName) =>
        page.Locator("main div.rounded-island", new() { Has = page.Locator("img.avatar"), HasText = displayName });

    /// <summary>Signs in a browser of its own and opens the credentials tab.</summary>
    private async Task<IPage> OpenSettingsAsync(string signInName, string password)
    {
        var page = await SignInAsync(await NewContextAsync(), signInName, password);
        await page.WaitForURLAsync(url => !url.Contains("/auth/"));
        await page.GotoAsync(BaseUrl + SETTINGS_PATH);
        await WaitUntilInteractiveAsync(page);
        await ExpectUsualSettingsAsync(page);
        return page;
    }

    private async Task ExpectRefusedAsync(string signInName, string password)
    {
        var page = await SignInAsync(await NewContextAsync(), signInName, password);
        await Expect(SignInError(page)).ToHaveTextAsync(UNKNOWN_SIGN_IN);
        Assert.That(page.Url, Does.Contain("/auth/login"));
    }

    private async Task ExpectSignedInAsync(string signInName, string password)
    {
        var page = await SignInAsync(await NewContextAsync(), signInName, password);
        await page.WaitForURLAsync(url => !url.Contains("/auth/"));
    }

    [Test]
    public async Task User_AddedWithOnlyAUserName_SignsInWithItAndChoosesAPassword()
    {
        var admin = await AddUserAsync("Bob Tester", "bob.tester", string.Empty);
        await Expect(UserCard(admin, "Bob Tester")).ToContainTextAsync("@bob.tester");
        await Expect(UserCard(admin, "Bob Tester")).ToContainTextAsync("No email address");

        var context = await NewContextAsync();
        var page = await SignInAsync(context, "Bob.Tester", PASSWORD);
        await page.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await WaitUntilInteractiveAsync(page);

        var form = RequiredCredentials(page);
        await Expect(UserName(form)).ToHaveValueAsync("bob.tester");
        await Expect(Email(form)).ToHaveValueAsync(string.Empty);
        await SetRequiredCredentialsAsync(page, NEW_PASSWORD);

        var signedIn = await SignInAsync(context, "bob.tester", NEW_PASSWORD);
        await signedIn.WaitForURLAsync(url => !url.Contains("/auth/"));
        await signedIn.GotoAsync(BaseUrl + SETTINGS_PATH);
        await ExpectUsualSettingsAsync(signedIn);
    }

    [Test]
    public async Task UserName_ChangedInTheSettings_IsTheOneToSignInWith()
    {
        await AddUserAsync("Carol Tester", "carol", "carol@example.com");
        await App.SkipNewCredentialsAsync();

        var page = await OpenSettingsAsync("carol", PASSWORD);
        var form = Form(page, "Save username");
        await UserName(form).FillAsync("caroline");
        await CurrentPassword(form).FillAsync(PASSWORD);
        await SaveAsync(form);

        await Expect(page.GetByText("Your username was saved.")).ToBeVisibleAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("You can sign in with caroline.");

        await page.ReloadAsync();
        await WaitUntilInteractiveAsync(page);
        await ExpectUsualSettingsAsync(page);
        Assert.That(page.Url, Does.EndWith(SETTINGS_PATH), "Changing the username signed the user out.");

        await ExpectRefusedAsync("carol", PASSWORD);
        await ExpectSignedInAsync("caroline", PASSWORD);
        await ExpectSignedInAsync("carol@example.com", PASSWORD);
    }

    [Test]
    public async Task EmailAddress_RemovedInTheSettings_LeavesTheUserNameAsTheOnlyWayIn()
    {
        await AddUserAsync("Dave Tester", "dave", "dave@example.com");
        await App.SkipNewCredentialsAsync();

        var page = await OpenSettingsAsync("dave@example.com", PASSWORD);
        var emailForm = Form(page, "Save email");
        await Email(emailForm).FillAsync(string.Empty);
        await CurrentPassword(emailForm).FillAsync(PASSWORD);
        await SaveAsync(emailForm);

        await Expect(page.GetByText("Your email address was removed.")).ToBeVisibleAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("You don't have an email address");

        // The username is now the only way in, so it can't go too.
        var userNameForm = Form(page, "Save username");
        await UserName(userNameForm).FillAsync(string.Empty);
        await CurrentPassword(userNameForm).FillAsync(PASSWORD);
        await SaveAsync(userNameForm);

        await Expect(UserNameError(userNameForm)).ToContainTextAsync("Add an email address first");
        await Expect(page.Locator("main")).ToContainTextAsync("You can sign in with dave.");

        await ExpectRefusedAsync("dave@example.com", PASSWORD);
        await ExpectSignedInAsync("dave", PASSWORD);
    }

    [Test]
    public async Task SignIn_WithAnUnknownNameOrAWrongPassword_IsRefused()
    {
        await ExpectRefusedAsync("nobody", PASSWORD);
        await ExpectRefusedAsync(Constants.Defaults.ADMIN_EMAIL, "wrong-password");
    }

    [Test]
    public async Task SignInPage_WithoutAnOidcProvider_OffersOnlyPasswords()
    {
        var page = await (await NewContextAsync()).NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/auth/login");

        await Expect(page.Locator("#password-sign-in")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Sign in with") })).ToHaveCountAsync(0);
        await Expect(page.GetByText("Sign in with a password instead")).ToHaveCountAsync(0);
    }
}
