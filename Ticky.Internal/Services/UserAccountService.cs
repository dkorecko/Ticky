using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Ticky.Base.Validation;

namespace Ticky.Internal.Services;

/// <summary>
/// Creates, changes and deletes accounts, both for administrators and for people changing their own account, so
/// every path follows the same rules. People sign in with a user name they chose or with their e-mail address, so an
/// account always has at least one of the two. Without a chosen user name, Identity's user name holds the e-mail
/// address and changes with it (see <see cref="User.HasOwnUserName"/>).
/// </summary>
/// <remarks>
/// Each call works in a service scope of its own. Blazor keeps one scope for the whole circuit, so a
/// <see cref="UserManager{TUser}"/> injected into a component keeps the users it has loaded and would later save
/// those stale copies over newer changes. Each call also saves the account at most once, so a change either applies
/// fully or not at all.
/// </remarks>
public partial class UserAccountService(IServiceScopeFactory scopeFactory, ILogger<UserAccountService> logger)
{
    private const string EMAIL_TAKEN = "This email address is already used by another account.";
    private const string USER_NAME_TAKEN = "This username is already used by another account.";
    private const string NO_SIGN_IN_NAME = "Enter a username or an email address: one of them is needed to sign in.";
    private const string WRONG_CURRENT_PASSWORD =
        "Your current password is incorrect. If you've forgotten it, ask an administrator to reset it.";
    private const string NOT_ADMIN = "Only administrators can manage users.";
    private const string USER_NOT_FOUND = "This user no longer exists.";

    private static readonly EmailAddressAttribute EmailValidator = new();

    public async Task<HashSet<int>> GetAdminIdsAsync()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>();

        var ids = await db
            .UserClaims.Where(x => x.ClaimType == ClaimTypes.Role && x.ClaimValue == Constants.Roles.Admin)
            .Select(x => x.UserId)
            .ToListAsync();

        return [.. ids];
    }

    /// <summary>
    /// Creates an account for someone else. They have to replace the password when they first sign in. Either
    /// <paramref name="userName"/> or <paramref name="email"/> may be empty, but not both.
    /// </summary>
    public async Task<UserAccountResult> CreateUserAsync(
        int actingUserId,
        string displayName,
        string? userName,
        string? email,
        string password
    )
    {
        var result = new UserAccountResult();
        var name = ValidateDisplayName(displayName, result);
        var (ownUserName, address) = ValidateSignInNames(userName, email, result);

        if (string.IsNullOrEmpty(password))
            result.AddError(UserAccountField.NewPassword, "A password is required.");

        if (!result.Succeeded)
            return result;

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);

        if (!await IsAdminAsync(db, actingUserId))
            return UserAccountResult.Fail(UserAccountField.General, NOT_ADMIN);

        if (address is not null && await db.Users.IsEmailTakenAsync(address))
            result.AddError(UserAccountField.Email, EMAIL_TAKEN);

        if (ownUserName is not null && await db.Users.IsUserNameTakenAsync(ownUserName))
            result.AddError(UserAccountField.UserName, USER_NAME_TAKEN);

        if (!result.Succeeded)
            return result;

        var user = new User
        {
            DisplayName = name!,
            UserName = ownUserName ?? address,
            Email = address,
            // The administrator vouches for the address. Unconfirmed accounts are treated as unfinished sign-ups.
            EmailConfirmed = true,
            NeedsNewCredentials = true,
            ProfilePictureFileName = await TryGenerateAvatarAsync(scope.ServiceProvider, name!)
        };

        await SaveAsync(user, result, () => userManager.CreateAsync(user, password));
        return result;
    }

    /// <summary>
    /// An administrator's changes to an account. The name is always given, and the user name and e-mail as they should
    /// be afterwards: empty removes one, as long as the other is set. <paramref name="newPassword"/> is optional, and
    /// only when it is set does <paramref name="requirePasswordChange"/> decide whether the user has to replace it at
    /// their next sign-in. Administrators change their own password in their settings instead, where the current
    /// password is checked.
    /// </summary>
    public async Task<UserAccountResult> UpdateUserAsync(
        int actingUserId,
        int userId,
        string displayName,
        string? userName,
        string? email,
        string? newPassword,
        bool requirePasswordChange
    )
    {
        var result = new UserAccountResult();
        var name = ValidateDisplayName(displayName, result);
        var (ownUserName, address) = ValidateSignInNames(userName, email, result);
        var setsPassword = !string.IsNullOrEmpty(newPassword);

        if (setsPassword && actingUserId == userId)
            result.AddError(
                UserAccountField.NewPassword,
                "Change your own password in your settings, where your current password is checked."
            );

        if (!result.Succeeded)
            return result;

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);

        if (!await IsAdminAsync(db, actingUserId))
            return UserAccountResult.Fail(UserAccountField.General, NOT_ADMIN);

        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        ApplyDisplayName(user, name!, result);
        await ApplySignInNamesAsync(db, user, ownUserName, address, result);

        if (setsPassword)
        {
            await ApplyPasswordAsync(userManager, user, newPassword!, result);
            user.NeedsNewCredentials = requirePasswordChange;

            // A reset is also how a locked account gets back in, so it ends the lockout and forgets earlier failures.
            if (result.PasswordChanged)
            {
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;

                // The new password is how people take back an account that may have been compromised, so tokens made
                // before it stop working. They're saved together with the password: both change or neither does.
                await RevokeApiTokensAsync(db, user.Id);
            }
        }

        if (!result.Succeeded || !result.AnythingChanged)
            return result;

        if (result.DisplayNameChanged)
            await RefreshGeneratedAvatarAsync(scope.ServiceProvider, user);

        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    /// <remarks>
    /// Administrators can't delete themselves, so the administrator doing the deleting always remains and the last
    /// administrator can never be removed.
    /// </remarks>
    public async Task<UserAccountResult> DeleteUserAsync(int actingUserId, int userId)
    {
        if (actingUserId == userId)
            return UserAccountResult.Fail(UserAccountField.General, "You can't delete your own account.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>();

        if (!await IsAdminAsync(db, actingUserId))
            return UserAccountResult.Fail(UserAccountField.General, NOT_ADMIN);

        if (await db.Users.Where(x => x.Id == userId).ExecuteDeleteAsync() == 0)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        return new UserAccountResult();
    }

    public async Task<UserAccountResult> ChangeDisplayNameAsync(int userId, string displayName)
    {
        var result = new UserAccountResult();
        var name = ValidateDisplayName(displayName, result);

        if (!result.Succeeded)
            return result;

        await using var scope = scopeFactory.CreateAsyncScope();
        var (_, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        ApplyDisplayName(user, name!, result);

        if (!result.DisplayNameChanged)
            return result;

        await RefreshGeneratedAvatarAsync(scope.ServiceProvider, user);
        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    /// <summary>
    /// Changes the user's e-mail address after checking their current password, or removes it when
    /// <paramref name="newEmail"/> is empty and they have a user name to sign in with. Existing sign-ins keep working:
    /// the password, which is what proves who someone is, stays the same.
    /// </summary>
    public async Task<UserAccountResult> ChangeEmailAsync(int userId, string currentPassword, string? newEmail)
    {
        var result = new UserAccountResult();
        var address = string.IsNullOrWhiteSpace(newEmail) ? null : ValidateEmail(newEmail, result);

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        CheckCurrentPassword(userManager, user, currentPassword, result);

        if (!result.Succeeded)
            return result;

        if (address is null && !user.HasOwnUserName)
            return UserAccountResult.Fail(
                UserAccountField.Email,
                "Choose a username first: without an email address, you sign in with it."
            );

        if (address is null && user.Email is null)
            return UserAccountResult.Fail(UserAccountField.Email, "Enter an email address.");

        await ApplySignInNamesAsync(db, user, user.OwnUserName, address, result);

        if (result.Succeeded && !result.EmailChanged)
            result.AddError(UserAccountField.Email, "This is already your email address.");

        if (!result.Succeeded)
            return result;

        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    /// <summary>
    /// Sets or changes the user name the user signs in with, after checking their current password, or removes it
    /// when <paramref name="newUserName"/> is empty and they have an e-mail address to sign in with instead.
    /// </summary>
    public async Task<UserAccountResult> ChangeUserNameAsync(int userId, string currentPassword, string? newUserName)
    {
        var result = new UserAccountResult();
        var ownUserName = string.IsNullOrWhiteSpace(newUserName) ? null : ValidateUserName(newUserName, result);

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        CheckCurrentPassword(userManager, user, currentPassword, result);

        if (!result.Succeeded)
            return result;

        if (ownUserName is null && user.Email is null)
            return UserAccountResult.Fail(
                UserAccountField.UserName,
                "Add an email address first: without a username, you sign in with it."
            );

        if (ownUserName is null && !user.HasOwnUserName)
            return UserAccountResult.Fail(UserAccountField.UserName, "Enter a username.");

        await ApplySignInNamesAsync(db, user, ownUserName, user.Email, result);

        if (result.Succeeded && !result.UserNameChanged)
            result.AddError(UserAccountField.UserName, "This is already your username.");

        if (!result.Succeeded)
            return result;

        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    /// <summary>
    /// Changes the user's password after checking the current one. This renews the security stamp, so the user's
    /// existing sign-ins, including the current one, stop being valid.
    /// </summary>
    public async Task<UserAccountResult> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        var result = new UserAccountResult();

        if (string.IsNullOrEmpty(newPassword))
            result.AddError(UserAccountField.NewPassword, "Enter a new password.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var (_, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        CheckCurrentPassword(userManager, user, currentPassword, result);

        if (!result.Succeeded)
            return result;

        if (IsCurrentPassword(userManager, user, newPassword))
            return UserAccountResult.Fail(
                UserAccountField.NewPassword,
                "Choose a password that is different from your current one."
            );

        await ApplyPasswordAsync(userManager, user, newPassword, result);

        if (!result.Succeeded)
            return result;

        user.NeedsNewCredentials = false;
        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    /// <summary>
    /// Sets the credentials of an account that has to replace the ones it was given (the default administrator, or
    /// an account an administrator created or reset). The current password isn't asked for, so this only works from
    /// a sign-in made with the current password: a session from before an administrator reset the password must
    /// sign in again first.
    /// </summary>
    public async Task<UserAccountResult> SetRequiredCredentialsAsync(
        int userId,
        ClaimsPrincipal session,
        string? userName,
        string? email,
        string newPassword
    )
    {
        var result = new UserAccountResult();
        var (ownUserName, address) = ValidateSignInNames(userName, email, result);

        if (string.IsNullOrEmpty(newPassword))
            result.AddError(UserAccountField.NewPassword, "Enter a new password.");

        if (!result.Succeeded)
            return result;

        await using var scope = scopeFactory.CreateAsyncScope();
        var (db, userManager) = Resolve(scope);
        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null)
            return UserAccountResult.Fail(UserAccountField.General, USER_NOT_FOUND);

        if (!user.NeedsNewCredentials)
            return UserAccountResult.Fail(UserAccountField.General, "Your credentials have already been set.");

        var claims = userManager.Options.ClaimsIdentity;

        if (
            session.FindFirstValue(claims.UserIdClaimType) != user.Id.ToString()
            || session.FindFirstValue(claims.SecurityStampClaimType) != user.SecurityStamp
        )
        {
            result.AddError(
                UserAccountField.General,
                "Your password was changed after you signed in. Sign in again with the new one."
            );
            result.SignInRequired = true;
            return result;
        }

        await ApplySignInNamesAsync(db, user, ownUserName, address, result);

        if (IsCurrentPassword(userManager, user, newPassword))
            result.AddError(
                UserAccountField.NewPassword,
                "Choose a password that is different from the one you signed in with."
            );
        else
            await ApplyPasswordAsync(userManager, user, newPassword, result);

        if (!result.Succeeded)
            return result;

        user.NeedsNewCredentials = false;
        await SaveAsync(user, result, () => userManager.UpdateAsync(user));
        return result;
    }

    private static (DataContext Db, UserManager<User> UserManager) Resolve(AsyncServiceScope scope) =>
        (
            scope.ServiceProvider.GetRequiredService<DataContext>(),
            scope.ServiceProvider.GetRequiredService<UserManager<User>>()
        );

    private static Task<bool> IsAdminAsync(DataContext db, int userId) =>
        db.UserClaims.AnyAsync(x =>
            x.UserId == userId && x.ClaimType == ClaimTypes.Role && x.ClaimValue == Constants.Roles.Admin
        );

    /// <summary>Trims the name and checks it. Returns null, and adds an error, when it can't be used.</summary>
    private static string? ValidateDisplayName(string? displayName, UserAccountResult result)
    {
        var name = displayName?.Trim() ?? string.Empty;

        if (name.Length == 0)
            result.AddError(UserAccountField.DisplayName, "A name is required.");
        else if (name.Length > Constants.Limits.MAX_DISPLAY_NAME_LENGTH)
            result.AddError(
                UserAccountField.DisplayName,
                $"The name can be at most {Constants.Limits.MAX_DISPLAY_NAME_LENGTH} characters long."
            );
        else if (name.Any(char.IsControl))
            result.AddError(UserAccountField.DisplayName, "The name can't contain line breaks or similar characters.");
        else
            return name;

        return null;
    }

    /// <summary>Trims the address and checks it. Returns null, and adds an error, when it can't be used.</summary>
    private static string? ValidateEmail(string? email, UserAccountResult result)
    {
        var address = email?.Trim() ?? string.Empty;

        if (address.Length == 0)
            result.AddError(UserAccountField.Email, "An email address is required.");
        else if (address.Length > Constants.Limits.MAX_EMAIL_LENGTH)
            result.AddError(
                UserAccountField.Email,
                $"The email address can be at most {Constants.Limits.MAX_EMAIL_LENGTH} characters long."
            );
        else if (!EmailValidator.IsValid(address))
            result.AddError(UserAccountField.Email, "This is not a valid email address.");
        else
            return address;

        return null;
    }

    /// <summary>Trims the user name and checks it. Returns null, and adds an error, when it can't be used.</summary>
    private static string? ValidateUserName(string? userName, UserAccountResult result)
    {
        var name = userName?.Trim() ?? string.Empty;

        if (UserNameAttribute.Check(name) is { } error)
        {
            result.AddError(UserAccountField.UserName, error);
            return null;
        }

        return name;
    }

    /// <summary>
    /// Checks the user name and e-mail an account should have. Each may be empty, which leaves it out, but not both,
    /// since people sign in with one of them. Returns the trimmed values, with null for the ones left out or invalid.
    /// </summary>
    private static (string? UserName, string? Email) ValidateSignInNames(
        string? userName,
        string? email,
        UserAccountResult result
    )
    {
        var hasUserName = !string.IsNullOrWhiteSpace(userName);
        var hasEmail = !string.IsNullOrWhiteSpace(email);

        // Shown once, on the first of the two fields; every form with both fields has the user name first.
        if (!hasUserName && !hasEmail)
        {
            result.AddError(UserAccountField.UserName, NO_SIGN_IN_NAME);
            return (null, null);
        }

        return (
            hasUserName ? ValidateUserName(userName, result) : null,
            hasEmail ? ValidateEmail(email, result) : null
        );
    }

    private static void ApplyDisplayName(User user, string name, UserAccountResult result)
    {
        if (string.Equals(user.DisplayName, name, StringComparison.Ordinal))
            return;

        user.DisplayName = name;
        result.DisplayNameChanged = true;
    }

    /// <summary>
    /// Gives the account the user name and e-mail address it should have, both already validated, and at least one of
    /// them set. Without <paramref name="ownUserName"/>, Identity's user name becomes the address, which the person
    /// then signs in with. Identity updates the normalized forms when saving.
    /// </summary>
    private static async Task ApplySignInNamesAsync(
        DataContext db,
        User user,
        string? ownUserName,
        string? email,
        UserAccountResult result
    )
    {
        var userName = ownUserName ?? email!;
        var addressChanged = !string.Equals(user.Email, email, StringComparison.Ordinal);

        // The address also changes as what the account signs in with when it becomes the user name again: after a
        // removed user name, or one that drifted from the e-mail, which saving the same address repairs.
        var emailChanged =
            addressChanged
            || (ownUserName is null && !string.Equals(user.UserName, userName, StringComparison.Ordinal));
        var userNameChanged = !string.Equals(user.OwnUserName, ownUserName, StringComparison.Ordinal);

        if (!emailChanged && !userNameChanged)
            return;

        if (emailChanged && email is not null && await db.Users.IsEmailTakenAsync(email, user.Id))
            result.AddError(UserAccountField.Email, EMAIL_TAKEN);

        if (
            userNameChanged
            && ownUserName is not null
            && await db.Users.IsUserNameTakenAsync(ownUserName, user.Id)
        )
            result.AddError(UserAccountField.UserName, USER_NAME_TAKEN);

        if (!result.Succeeded)
            return;

        user.Email = email;
        user.UserName = userName;

        // Nothing asks to confirm a changed address, and an unconfirmed account counts as an unfinished sign-up. Adding
        // or removing a user name doesn't vouch for the address, so it leaves an unfinished sign-up unfinished.
        if (addressChanged)
            user.EmailConfirmed = true;

        result.EmailChanged |= emailChanged;
        result.UserNameChanged |= userNameChanged;
    }

    /// <summary>
    /// Checks the new password against the configured rules and sets it. Like <see cref="UserManager{TUser}"/>, it
    /// renews the security stamp, which ends sign-ins made with the old password.
    /// </summary>
    private static async Task ApplyPasswordAsync(
        UserManager<User> userManager,
        User user,
        string password,
        UserAccountResult result
    )
    {
        var errors = new List<IdentityError>();

        foreach (var validator in userManager.PasswordValidators)
            errors.AddRange((await validator.ValidateAsync(userManager, user, password)).Errors);

        if (errors.Count > 0)
        {
            AddIdentityErrors(errors, user, result);
            return;
        }

        user.PasswordHash = userManager.PasswordHasher.HashPassword(user, password);
        user.SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        result.PasswordChanged = true;
    }

    /// <remarks>Only marks the tokens: the caller's next save on <paramref name="db"/> stores the change.</remarks>
    private static async Task RevokeApiTokensAsync(DataContext db, int userId)
    {
        var now = DateTime.Now;
        var tokens = await db.ApiTokens.Where(x => x.UserId == userId && x.RevokedAt == null).ToListAsync();

        foreach (var token in tokens.Where(x => x.IsActiveAt(now)))
            token.RevokedAt = now;
    }

    /// <summary>
    /// Checks the password someone confirms a change to their own account with. Accounts made by signing in through
    /// OIDC have none until they set one, and the sign-in itself is their proof, as it is for setting the first one.
    /// </summary>
    private static void CheckCurrentPassword(
        UserManager<User> userManager,
        User user,
        string currentPassword,
        UserAccountResult result
    )
    {
        if (user.PasswordHash is null)
            return;

        if (string.IsNullOrEmpty(currentPassword))
            result.AddError(UserAccountField.CurrentPassword, "Enter your current password.");
        else if (result.Succeeded && !IsCurrentPassword(userManager, user, currentPassword))
            result.AddError(UserAccountField.CurrentPassword, WRONG_CURRENT_PASSWORD);
    }

    /// <remarks>Doesn't save anything, unlike <see cref="UserManager{TUser}.CheckPasswordAsync"/>.</remarks>
    private static bool IsCurrentPassword(UserManager<User> userManager, User user, string password) =>
        user.PasswordHash is not null
        && !string.IsNullOrEmpty(password)
        && userManager.PasswordHasher.VerifyHashedPassword(user, user.PasswordHash, password)
            != PasswordVerificationResult.Failed;

    /// <summary>
    /// Generated avatars show the user's initials, so a new one is made after a name change. Uploaded pictures stay.
    /// </summary>
    private async Task RefreshGeneratedAvatarAsync(IServiceProvider services, User user)
    {
        if (!AvatarService.ShowsName || !AvatarService.IsGenerated(user.ProfilePictureFileName))
            return;

        // CleanupHostedService removes the old file once nothing points to it.
        user.ProfilePictureFileName =
            await TryGenerateAvatarAsync(services, user.DisplayName) ?? user.ProfilePictureFileName;
    }

    /// <summary>Returns null when the avatar can't be generated, e.g. while the avatar website is down.</summary>
    private async Task<string?> TryGenerateAvatarAsync(IServiceProvider services, string name)
    {
        try
        {
            return await services.GetRequiredService<AvatarService>().FetchAvatarAsync(name);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not generate an avatar, so the account keeps its current one.");
            return null;
        }
    }

    private async Task SaveAsync(User user, UserAccountResult result, Func<Task<IdentityResult>> save)
    {
        try
        {
            AddIdentityErrors((await save()).Errors, user, result);
        }
        // Another account saved the same address or user name a moment ago, and the unique index refused this one.
        catch (DbUpdateException ex) when (ex.IsEmailClash())
        {
            result.AddError(UserAccountField.Email, EMAIL_TAKEN);
        }
        // Without a chosen user name, the user name is the e-mail address.
        catch (DbUpdateException ex) when (ex.IsUserNameClash())
        {
            if (user.HasOwnUserName)
                result.AddError(UserAccountField.UserName, USER_NAME_TAKEN);
            else
                result.AddError(UserAccountField.Email, EMAIL_TAKEN);
        }
        catch (DbUpdateException ex)
        {
            logger.LogWarning(ex, "Saving user {UserId} failed.", user.Id);
            result.AddError(UserAccountField.General, "The changes couldn't be saved. Please try again.");
        }
    }

    /// <summary>Turns Identity's errors into ones attached to the field they are about.</summary>
    private static void AddIdentityErrors(IEnumerable<IdentityError> errors, User user, UserAccountResult result)
    {
        foreach (var error in errors)
        {
            switch (error.Code)
            {
                case nameof(IdentityErrorDescriber.DuplicateUserName) when user.HasOwnUserName:
                    result.AddError(UserAccountField.UserName, USER_NAME_TAKEN);
                    break;
                case nameof(IdentityErrorDescriber.DuplicateUserName):
                case nameof(IdentityErrorDescriber.DuplicateEmail):
                    result.AddError(UserAccountField.Email, EMAIL_TAKEN);
                    break;
                // Without a chosen user name, the user name is the e-mail address.
                case nameof(IdentityErrorDescriber.InvalidUserName) when user.HasOwnUserName:
                    result.AddError(UserAccountField.UserName, error.Description);
                    break;
                case nameof(IdentityErrorDescriber.InvalidUserName):
                    result.AddError(
                        UserAccountField.Email,
                        "This email address contains characters that can't be used for signing in."
                    );
                    break;
                case nameof(IdentityErrorDescriber.InvalidEmail):
                    result.AddError(UserAccountField.Email, error.Description);
                    break;
                case nameof(IdentityErrorDescriber.PasswordMismatch):
                    result.AddError(UserAccountField.CurrentPassword, WRONG_CURRENT_PASSWORD);
                    break;
                case nameof(IdentityErrorDescriber.ConcurrencyFailure):
                    result.AddError(
                        UserAccountField.General,
                        "This account was changed somewhere else in the meantime. Please try again."
                    );
                    break;
                default:
                    result.AddError(
                        error.Code.StartsWith("Password", StringComparison.Ordinal)
                            ? UserAccountField.NewPassword
                            : UserAccountField.General,
                        error.Description
                    );
                    break;
            }
        }
    }
}
