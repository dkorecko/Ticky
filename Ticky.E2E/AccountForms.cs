using static Microsoft.Playwright.Assertions;

namespace Ticky.E2E;

/// <summary>The sign-in page and the forms of the settings' credentials tab.</summary>
internal static class AccountForms
{
    public const string SETTINGS_PATH = "/settings/3";

    public const string UNKNOWN_SIGN_IN = "The provided username/password combination does not exist.";

    // The placeholders of the fields.
    private const string USER_NAME = "jdoe";
    private const string EMAIL = "sample@email.com";

    /// <summary>The form that keeps a user on the settings until they choose their own credentials.</summary>
    public static ILocator RequiredCredentials(IPage page) => Form(page, "Save and continue");

    /// <summary>A form of the credentials tab, by the text of its button.</summary>
    public static ILocator Form(IPage page, string button) =>
        page.Locator("form", new() { Has = page.Locator("button[type=submit]", new() { HasText = button }) });

    public static ILocator UserName(ILocator form) => form.GetByPlaceholder(USER_NAME, new() { Exact = true });

    public static ILocator Email(ILocator form) => form.GetByPlaceholder(EMAIL, new() { Exact = true });

    public static ILocator CurrentPassword(ILocator form) => form.GetByPlaceholder("Current password", new() { Exact = true });

    /// <summary>The message under the username field of the form.</summary>
    public static ILocator UserNameError(ILocator form) =>
        // Inside Has, a locator is looked for within the outer one, so it can't start from the form again.
        form.Locator(".form-group", new() { Has = form.Page.GetByPlaceholder(USER_NAME, new() { Exact = true }) }).Locator(".validation-message");

    public static ILocator SignInError(IPage page) => page.Locator(".field-validation-error");

    public static Task SaveAsync(ILocator form) => form.Locator("button[type=submit]").ClickAsync();

    /// <summary>Saves the form of the first sign-in with this new password and waits until it has signed the user out.</summary>
    public static async Task SetRequiredCredentialsAsync(IPage page, string password)
    {
        var form = RequiredCredentials(page);
        await form.GetByPlaceholder("New password", new() { Exact = true }).FillAsync(password);
        await form.GetByPlaceholder("Repeat new password", new() { Exact = true }).FillAsync(password);
        await SaveAsync(form);
        await page.WaitForURLAsync(url => url.Contains("/auth/login"));
    }

    /// <summary>Waits until the page shows the usual credentials tab, not the form of the first sign-in.</summary>
    public static Task ExpectUsualSettingsAsync(IPage page) => Expect(Form(page, "Save username")).ToBeVisibleAsync();
}
