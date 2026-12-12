using Microsoft.AspNetCore.Authentication;
using Ticky.Web.Auth;

namespace Ticky.Web.Pages.Auth;

/// <summary>
/// Sends people to the OIDC provider and handles their return: signing in to the account linked to their login there,
/// creating one, or linking the login to the account they are signed in to. Only ever redirects.
/// </summary>
public class ExternalModel(SignInManager<User> signInManager, UserAccountService accounts, ILogger<ExternalModel> logger)
    : PageModel
{
    /// <summary>The query parameter of the settings page that tells how linking went.</summary>
    public const string LINK_QUERY = "externalLink";

    public IActionResult OnGet() => LocalRedirect(Constants.Mappings.LOGIN_PATH);

    public async Task<IActionResult> OnPostSignInAsync(string? returnUrl = null)
    {
        if (!Constants.Oidc.ENABLED)
            return NotFound();

        var callback = Url.Page("/Auth/External", "SignInCallback", new { returnUrl = LocalOrHome(returnUrl) });
        var properties = signInManager.ConfigureExternalAuthenticationProperties(Constants.Oidc.SCHEME, callback);
        return await ChallengeAsync(properties, $"{Constants.Mappings.LOGIN_PATH}?externalError={ExternalSignInError.FAILED}");
    }

    public async Task<IActionResult> OnGetSignInCallbackAsync(string? returnUrl = null)
    {
        var info = await signInManager.GetExternalLoginInfoAsync();

        if (info is null)
            return await SignInErrorAsync(ExternalSignInError.FAILED);

        // Also refuses locked accounts and unfinished sign-ups, as signing in with a password does.
        var result = await signInManager.ExternalLoginSignInAsync(
            info.LoginProvider,
            info.ProviderKey,
            isPersistent: true,
            bypassTwoFactor: true
        );

        if (result.Succeeded)
            return LocalRedirect(LocalOrHome(returnUrl));

        if (result.IsLockedOut)
            return await SignInErrorAsync(ExternalSignInError.LOCKED_OUT);

        if (result.IsNotAllowed)
            return await SignInErrorAsync(ExternalSignInError.NOT_ALLOWED);

        // No account is linked to this login yet.
        if (!Constants.Oidc.CREATE_ACCOUNTS)
            return await SignInErrorAsync(ExternalSignInError.NOT_LINKED);

        var (created, user) = await accounts.CreateExternalAccountAsync(ToIdentity(info));

        if (user is null)
            return await SignInErrorAsync(
                created.Errors.Any(x => x.Field == UserAccountField.Email)
                    ? ExternalSignInError.EMAIL_TAKEN
                    : ExternalSignInError.FAILED
            );

        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        await signInManager.SignInAsync(user, isPersistent: true, info.LoginProvider);
        return LocalRedirect(LocalOrHome(returnUrl));
    }

    public async Task<IActionResult> OnPostLinkAsync()
    {
        if (!Constants.Oidc.ENABLED)
            return NotFound();

        if (!signInManager.IsSignedIn(User))
            return LocalRedirect(Constants.Mappings.LOGIN_PATH);

        // The user ID travels with the request to the provider, and the callback only accepts it back for that user.
        var callback = Url.Page("/Auth/External", "LinkCallback");
        var properties = signInManager.ConfigureExternalAuthenticationProperties(
            Constants.Oidc.SCHEME,
            callback,
            signInManager.UserManager.GetUserId(User)
        );
        return await ChallengeAsync(properties, $"{Constants.Mappings.CREDENTIALS_PATH}?{LINK_QUERY}={ExternalLinkResult.Failed}");
    }

    public async Task<IActionResult> OnGetLinkCallbackAsync()
    {
        if (!signInManager.IsSignedIn(User))
            return LocalRedirect(Constants.Mappings.LOGIN_PATH);

        var userId = signInManager.UserManager.GetUserId(User)!;
        var info = await signInManager.GetExternalLoginInfoAsync(userId);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        var result = info is null
            ? ExternalLinkResult.Failed
            : await accounts.LinkExternalLoginAsync(int.Parse(userId), ToIdentity(info));

        return LocalRedirect($"{Constants.Mappings.CREDENTIALS_PATH}?{LINK_QUERY}={result}");
    }

    /// <summary>
    /// Sends the browser to the provider. The provider's settings are fetched first, so while it can't be reached, this
    /// goes to <paramref name="failed"/> with a message instead of an error page.
    /// </summary>
    private async Task<IActionResult> ChallengeAsync(AuthenticationProperties properties, string failed)
    {
        try
        {
            await HttpContext.ChallengeAsync(Constants.Oidc.SCHEME, properties);
            return new EmptyResult();
        }
        catch (Exception ex) when (!Response.HasStarted)
        {
            logger.LogWarning(ex, "Couldn't send the sign-in to the OIDC provider at {Authority}.", Constants.Oidc.AUTHORITY);
            return LocalRedirect(failed);
        }
    }

    private async Task<IActionResult> SignInErrorAsync(string error)
    {
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        return LocalRedirect($"{Constants.Mappings.LOGIN_PATH}?externalError={error}");
    }

    private string LocalOrHome(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Content("~/");

    private static ExternalIdentity ToIdentity(ExternalLoginInfo info)
    {
        string? Claim(string type) => info.Principal.FindFirstValue(type) is { Length: > 0 } value ? value : null;

        return new(
            info.LoginProvider,
            info.ProviderKey,
            Claim("name"),
            Claim("preferred_username"),
            Claim("email"),
            bool.TryParse(Claim("email_verified"), out var verified) && verified
        );
    }
}
