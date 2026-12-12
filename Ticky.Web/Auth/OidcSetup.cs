using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Ticky.Web.Auth;

/// <summary>
/// Signing in through an OpenID Connect provider, configured by the <c>OIDC_*</c> environment variables. The provider
/// signs people in to Identity's external cookie, and <c>/auth/external</c> then signs them in to their account.
/// </summary>
public static class OidcSetup
{
    /// <summary>The address the provider sends people back to. It has to be registered with the provider.</summary>
    public const string CALLBACK_PATH = "/signin-oidc";

    /// <summary>How long Ticky waits for the provider's answer when it asks it something directly.</summary>
    public static readonly TimeSpan BACKCHANNEL_TIMEOUT = TimeSpan.FromSeconds(15);

    /// <summary>Reads the settings into <see cref="Constants.Oidc"/>, and adds the provider when one is configured.</summary>
    public static AuthenticationBuilder AddOidc(this AuthenticationBuilder authentication, IConfiguration configuration)
    {
        var authority = configuration.GetValue<string>("OIDC_AUTHORITY")?.Trim();
        var clientId = configuration.GetValue<string>("OIDC_CLIENT_ID")?.Trim();
        var clientSecret = configuration.GetValue<string>("OIDC_CLIENT_SECRET");
        var scopes = configuration.GetValue("OIDC_SCOPES", "openid profile email");

        if (string.IsNullOrEmpty(authority) && string.IsNullOrEmpty(clientId))
            return authentication;

        if (string.IsNullOrEmpty(authority) || string.IsNullOrEmpty(clientId))
            throw new InvalidOperationException(
                $"Signing in through OIDC needs both OIDC_AUTHORITY and OIDC_CLIENT_ID. Check the repository for more information: {Constants.REPOSITORY_URL}."
            );

        Constants.Oidc.ENABLED = true;
        Constants.Oidc.AUTHORITY = authority;
        Constants.Oidc.DISPLAY_NAME = configuration.GetValue("OIDC_DISPLAY_NAME", Constants.Oidc.DISPLAY_NAME);
        Constants.Oidc.CREATE_ACCOUNTS = configuration.GetValue("OIDC_CREATE_ACCOUNTS", true);
        Constants.Oidc.HIDE_PASSWORD_SIGN_IN = configuration.GetValue("OIDC_HIDE_PASSWORD_SIGN_IN", false);

        return authentication.AddOpenIdConnect(
            Constants.Oidc.SCHEME,
            Constants.Oidc.DISPLAY_NAME,
            options =>
            {
                options.SignInScheme = IdentityConstants.ExternalScheme;
                options.Authority = authority;
                options.ClientId = clientId;
                // A public client has none and relies on PKCE alone.
                options.ClientSecret = string.IsNullOrEmpty(clientSecret) ? null : clientSecret;
                // A provider on plain HTTP is the administrator's choice, as Ticky's own address can be.
                options.RequireHttpsMetadata = authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                options.CallbackPath = CALLBACK_PATH;
                // A provider that doesn't answer shows a message after this, rather than after the default minute.
                options.BackchannelTimeout = BACKCHANNEL_TIMEOUT;

                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                // Back with a plain redirect rather than a cross-site POST: the correlation and nonce cookies can then
                // be Lax, which browsers also keep on plain-HTTP setups, where they drop SameSite=None cookies.
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

                options.Scope.Clear();

                // Without openid, the provider doesn't sign anyone in, so it is always asked for.
                foreach (var scope in scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend("openid").Distinct())
                    options.Scope.Add(scope);

                // The claims keep the provider's names (sub, email, preferred_username), as ExternalIdentity reads them.
                options.MapInboundClaims = false;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.ClaimActions.MapUniqueJsonKey("preferred_username", "preferred_username");
                options.ClaimActions.MapUniqueJsonKey("email_verified", "email_verified");
                options.SaveTokens = false;

                options.Events.OnTokenValidated = context =>
                {
                    // Identity finds the linked login by this claim.
                    var identity = (ClaimsIdentity)context.Principal!.Identity!;
                    var subject = identity.FindFirst("sub");

                    if (string.IsNullOrEmpty(subject?.Value))
                        context.Fail("The provider didn't say who signed in.");
                    else
                        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, LoginKey(subject.Issuer, subject.Value)));

                    return Task.CompletedTask;
                };

                // Cancelled at the provider: back to where it started, with a message, not an error page.
                options.Events.OnAccessDenied = context =>
                {
                    context.Response.Redirect(FailedPath(context.Properties));
                    context.HandleResponse();
                    return Task.CompletedTask;
                };

                // Anything else that went wrong, such as a wrong client secret or callback address, which the
                // administrator needs to see: the handler only logs it below the level Ticky shows.
                options.Events.OnRemoteFailure = context =>
                {
                    context
                        .HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger(typeof(OidcSetup))
                        .LogWarning(context.Failure, "Signing in through the OIDC provider at {Authority} failed.", authority);

                    context.Response.Redirect(FailedPath(context.Properties));
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            }
        );
    }

    /// <summary>Where to go back to after the provider sent no one back: the settings when linking, else the sign-in page.</summary>
    private static string FailedPath(AuthenticationProperties? properties) =>
        properties?.Items.ContainsKey("XsrfId") == true
            ? $"{Constants.Mappings.CREDENTIALS_PATH}?externalLink={ExternalLinkResult.Failed}"
            : $"{Constants.Mappings.LOGIN_PATH}?externalError={ExternalSignInError.FAILED}";

    /// <summary>
    /// What a linked login is stored under: the provider's ID for the person, which is only unique at that provider.
    /// With the issuer in it, switching to another provider leaves the old links unused rather than handing accounts
    /// to whoever has the same ID there. It is hashed: MySQL compares the column without regard to case or accents,
    /// while IDs that differ only in those can belong to different people, and some IDs are longer than its 255
    /// characters.
    /// </summary>
    public static string LoginKey(string issuer, string subject) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{issuer}|{subject}")));
}

/// <summary>Why signing in through the provider didn't work, as the sign-in page's <c>externalError</c> says.</summary>
public static class ExternalSignInError
{
    public const string FAILED = "failed";
    public const string NOT_LINKED = "not-linked";
    public const string EMAIL_TAKEN = "email-taken";
    public const string LOCKED_OUT = "locked-out";
    public const string NOT_ALLOWED = "not-allowed";

    /// <summary>The message for the code, or null for one this page doesn't know.</summary>
    public static string? Message(string? code) =>
        code switch
        {
            FAILED => $"Signing in with {Constants.Oidc.DISPLAY_NAME} didn't work. Please try again.",
            NOT_LINKED =>
                $"No account is linked to your {Constants.Oidc.DISPLAY_NAME} account. Sign in with your password, then link it in Settings, under Credentials.",
            EMAIL_TAKEN =>
                $"An account already has the e-mail address of your {Constants.Oidc.DISPLAY_NAME} account. Sign in to it with your password, then link {Constants.Oidc.DISPLAY_NAME} in Settings, under Credentials.",
            LOCKED_OUT => "This account is locked for a while after too many failed sign-in attempts.",
            NOT_ALLOWED => "This account's sign-up isn't finished. Please confirm your e-mail address first.",
            _ => null,
        };
}
