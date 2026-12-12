using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Ticky.Base.Validation;

namespace Ticky.Internal.Services;

/// <summary>Accounts that sign in through an OpenID Connect provider.</summary>
/// <remarks>
/// A login is only ever linked by its owner, signed in to Ticky at the time, or to an account the sign-in itself
/// creates. Nothing links a login to an existing account because the provider reports the same e-mail address: that
/// would hand the account to anyone who can get the provider to report it.
/// </remarks>
public partial class UserAccountService
{
    /// <summary>
    /// Creates an account for someone the provider vouches for, linked to their login there. It has no password: they
    /// sign in through the provider, and can set one in their settings. The address is only taken when the provider
    /// verified it, and the provider's user name when it is free, or else one made from it.
    /// </summary>
    /// <returns>The new account, or null with the reason in the result.</returns>
    public async Task<(UserAccountResult Result, User? User)> CreateExternalAccountAsync(ExternalIdentity identity)
    {
        var result = new UserAccountResult();
        var email = identity.EmailVerified ? ValidateEmail(identity.Email, new UserAccountResult()) : null;

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);

        if (email is not null && await db.Users.IsEmailTakenAsync(email))
            return (UserAccountResult.Fail(UserAccountField.Email, EMAIL_TAKEN), null);

        var ownUserName = await PickUserNameAsync(db, identity, needed: email is null);
        var name = PickDisplayName(identity, ownUserName ?? email!);

        var user = new User
        {
            DisplayName = name,
            UserName = ownUserName ?? email,
            Email = email,
            EmailConfirmed = email is not null,
            ProfilePictureFileName = await TryGenerateAvatarAsync(scope.ServiceProvider, name)
        };

        // The account and its login are saved together, so a failed link leaves no account nobody can sign in to.
        await using var transaction = await db.Database.BeginTransactionAsync();

        await SaveAsync(user, result, () => userManager.CreateAsync(user));

        if (result.Succeeded)
            await SaveAsync(
                user,
                result,
                () => userManager.AddLoginAsync(user, LoginInfo(identity))
            );

        if (!result.Succeeded)
            return (result, null);

        await transaction.CommitAsync();
        logger.LogInformation("Created account {UserId} for a sign-in through {Provider}.", user.Id, identity.Provider);
        return (result, user);
    }

    /// <summary>Links the login at the provider to the account of someone signed in to Ticky.</summary>
    public async Task<ExternalLinkResult> LinkExternalLoginAsync(int userId, ExternalIdentity identity)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var (_, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return ExternalLinkResult.Failed;

        var owner = await userManager.FindByLoginAsync(identity.Provider, identity.Key);

        if (owner is not null)
            return owner.Id == user.Id ? ExternalLinkResult.Linked : ExternalLinkResult.LinkedElsewhere;

        if ((await userManager.GetLoginsAsync(user)).Any(x => x.LoginProvider == identity.Provider))
            return ExternalLinkResult.AlreadyLinked;

        var result = new UserAccountResult();
        await SaveAsync(user, result, () => userManager.AddLoginAsync(user, LoginInfo(identity)));
        return result.Succeeded ? ExternalLinkResult.Linked : ExternalLinkResult.Failed;
    }

    /// <summary>Unlinks the provider, as long as the account has a password to sign in with instead.</summary>
    public async Task<UserAccountResult> UnlinkExternalLoginAsync(int userId, string provider)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var (_, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        if (user.PasswordHash is null)
            return UserAccountResult.Fail(
                UserAccountField.General,
                $"Set a password first: without {Constants.Oidc.DISPLAY_NAME}, you sign in with it."
            );

        var result = new UserAccountResult();

        foreach (var login in (await userManager.GetLoginsAsync(user)).Where(x => x.LoginProvider == provider))
        {
            await SaveAsync(user, result, () => userManager.RemoveLoginAsync(user, provider, login.ProviderKey));

            if (!result.Succeeded)
                break;
        }

        return result;
    }

    public async Task<SignInMethods> GetSignInMethodsAsync(int userId, string provider)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>();

        var hasPassword = await db.Users.AnyAsync(x => x.Id == userId && x.PasswordHash != null);
        var hasLogin = await db.UserLogins.AnyAsync(x => x.UserId == userId && x.LoginProvider == provider);
        return new SignInMethods(hasPassword, hasLogin);
    }

    private static UserLoginInfo LoginInfo(ExternalIdentity identity) =>
        new(identity.Provider, identity.Key, Constants.Oidc.DISPLAY_NAME);

    /// <summary>
    /// The provider's user name, if it can be used and is free. Without an address the account needs one to exist, so
    /// it is then made from what the provider shares, with a number added until it is free.
    /// </summary>
    private static async Task<string?> PickUserNameAsync(DataContext db, ExternalIdentity identity, bool needed)
    {
        var preferred = ToUserName(identity.PreferredUserName);

        if (preferred is not null && !await db.Users.IsUserNameTakenAsync(preferred))
            return preferred;

        if (!needed)
            return null;

        var stem = preferred ?? ToUserName(identity.Name) ?? ToUserName(identity.Email) ?? "user";

        for (var number = 2; ; number++)
        {
            var suffix = number.ToString(CultureInfo.InvariantCulture);
            var candidate = stem[..Math.Min(stem.Length, Constants.Limits.MAX_USER_NAME_LENGTH - suffix.Length)] + suffix;

            if (!await db.Users.IsUserNameTakenAsync(candidate))
                return candidate;
        }
    }

    /// <summary>
    /// Keeps what a user name may contain: accents are dropped, and of an address only the part before the @, which a
    /// user name can't contain. Null when too little is left.
    /// </summary>
    private static string? ToUserName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var at = value.IndexOf('@');
        var source = (at >= 0 ? value[..at] : value).Normalize(NormalizationForm.FormD);
        var name = new StringBuilder();

        foreach (var c in source)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
                name.Append(c);
            else if (char.IsWhiteSpace(c) && name.Length > 0 && name[^1] != '.')
                name.Append('.');
        }

        var userName = name.ToString().Trim('.');

        if (userName.Length > Constants.Limits.MAX_USER_NAME_LENGTH)
            userName = userName[..Constants.Limits.MAX_USER_NAME_LENGTH].TrimEnd('.');

        return UserNameAttribute.Check(userName) is null ? userName : null;
    }

    /// <summary>The full name the provider shares, or else its user name, or else what the person signs in with.</summary>
    private static string PickDisplayName(ExternalIdentity identity, string signInName)
    {
        // An e-mail address can be longer than a display name may be, so it is shortened like the others.
        foreach (var candidate in new[] { identity.Name, identity.PreferredUserName, signInName })
        {
            var name = new string((candidate ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();

            if (name.Length > Constants.Limits.MAX_DISPLAY_NAME_LENGTH)
                name = name[..Constants.Limits.MAX_DISPLAY_NAME_LENGTH].TrimEnd();

            if (name.Length > 0)
                return name;
        }

        return signInName;
    }
}
