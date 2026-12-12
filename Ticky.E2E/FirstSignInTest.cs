using Ticky.Base;
using static Microsoft.Playwright.Assertions;
using static Ticky.E2E.AccountForms;

namespace Ticky.E2E;

/// <summary>Setting up a new instance: the admin replaces the default credentials on their first sign-in.</summary>
public class FirstSignInTest : BrowserTest
{
    private const string PASSWORD = "owner-pass-1";

    protected override bool FirstRun => true;

    [Test]
    public async Task Admin_OnTheFirstSignIn_CanSwapTheEmailAddressForAUserName()
    {
        var page = await SignInAsync(Context, Constants.Defaults.ADMIN_EMAIL, Constants.Defaults.ADMIN_PASSWORD);
        await page.WaitForURLAsync(url => url.EndsWith(SETTINGS_PATH));
        await WaitUntilInteractiveAsync(page);

        var form = RequiredCredentials(page);
        await Expect(UserName(form)).ToHaveValueAsync(string.Empty);
        await Expect(Email(form)).ToHaveValueAsync(Constants.Defaults.ADMIN_EMAIL);

        // An empty field arrives as "", which a plain [EmailAddress] refuses before the service ever sees it.
        await Email(form).FillAsync(string.Empty);
        await form.GetByPlaceholder("New password", new() { Exact = true }).FillAsync(PASSWORD);
        await form.GetByPlaceholder("Repeat new password", new() { Exact = true }).FillAsync(PASSWORD);
        await SaveAsync(form);

        await Expect(UserNameError(form)).ToHaveTextAsync("Enter a username or an email address: one of them is needed to sign in.");
        await Expect(form.Locator(".validation-message")).ToHaveCountAsync(1);
        Assert.That(page.Url, Does.EndWith(SETTINGS_PATH), "Without a way to sign in, the credentials were saved anyway.");

        await UserName(form).FillAsync("owner");
        await SetRequiredCredentialsAsync(page, PASSWORD);

        var refused = await SignInAsync(Context, Constants.Defaults.ADMIN_EMAIL, PASSWORD);
        await Expect(SignInError(refused)).ToHaveTextAsync(UNKNOWN_SIGN_IN);

        var signedIn = await SignInAsync(Context, " OWNER ", PASSWORD);
        await signedIn.WaitForURLAsync(url => !url.Contains("/auth/"));
        await signedIn.GotoAsync(BaseUrl + SETTINGS_PATH);
        await ExpectUsualSettingsAsync(signedIn);
        await Expect(signedIn.Locator("main")).ToContainTextAsync("You can sign in with owner.");
        await Expect(signedIn.Locator("main")).ToContainTextAsync("You don't have an email address");
    }
}
