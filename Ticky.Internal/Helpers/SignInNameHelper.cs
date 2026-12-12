namespace Ticky.Internal.Helpers;

/// <summary>
/// Finds an account by what people know it by: the user name it signs in with, or its e-mail address. Used when
/// signing in and when adding someone to a board or project, and to keep both unique across accounts.
/// </summary>
public static class SignInNameHelper
{
    /// <summary>
    /// The account whose user name or e-mail address this is, ignoring case and surrounding spaces, or null when none
    /// is. Two accounts can only both match when an old account's user name drifted from its own address to another
    /// account's: chosen user names can't contain <c>@</c>. Then an address goes to the account it belongs to.
    /// </summary>
    public static Task<User?> FindBySignInNameAsync(this IQueryable<User> users, string? signInName)
    {
        var normalized = Normalize(signInName);

        if (normalized.Length == 0)
            return Task.FromResult<User?>(null);

        var matches = users.Where(x => x.NormalizedUserName == normalized || x.NormalizedEmail == normalized);
        var ordered = normalized.Contains('@')
            ? matches.OrderByDescending(x => x.NormalizedEmail == normalized)
            : matches.OrderByDescending(x => x.NormalizedUserName == normalized);

        return ordered.ThenBy(x => x.Id).FirstOrDefaultAsync();
    }

    /// <summary>
    /// Whether another account than <paramref name="exceptUserId"/> already uses the address, as its e-mail or as its
    /// user name. Identity doesn't require unique e-mails here, and old accounts can have a user name that drifted
    /// from their address.
    /// </summary>
    public static Task<bool> IsEmailTakenAsync(this IQueryable<User> users, string email, int exceptUserId = 0)
    {
        var normalized = Normalize(email);
        return users.AnyAsync(x =>
            x.Id != exceptUserId && (x.NormalizedEmail == normalized || x.NormalizedUserName == normalized)
        );
    }

    /// <summary>
    /// Whether another account than <paramref name="exceptUserId"/> already has the user name. Chosen user names
    /// can't contain <c>@</c>, so they never match the e-mail address that accounts without one sign in with.
    /// </summary>
    public static Task<bool> IsUserNameTakenAsync(this IQueryable<User> users, string userName, int exceptUserId = 0)
    {
        var normalized = Normalize(userName);
        return users.AnyAsync(x => x.Id != exceptUserId && x.NormalizedUserName == normalized);
    }

    /// <summary>
    /// Whether the database refused the save because another account has the address, which the checks above can miss
    /// when both save it at the same moment.
    /// </summary>
    public static bool IsEmailClash(this DbUpdateException exception) =>
        Mentions(exception, "EmailIndex", "AspNetUsers.NormalizedEmail");

    /// <summary>Whether the database refused the save because another account has the user name.</summary>
    public static bool IsUserNameClash(this DbUpdateException exception) =>
        Mentions(exception, "UserNameIndex", "AspNetUsers.NormalizedUserName");

    /// <summary>
    /// Whether the database's message names the unique index (MySQL) or its column (SQLite). The values it quotes are
    /// normalized to upper case, so they can't pass for one of these names.
    /// </summary>
    private static bool Mentions(DbUpdateException exception, params string[] names)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return names.Any(x => message.Contains(x, StringComparison.Ordinal));
    }

    /// <summary>The same as Identity's default lookup normalizer, used for both user names and e-mails.</summary>
    private static string Normalize(string? value) =>
        value?.Trim().Normalize().ToUpperInvariant() ?? string.Empty;
}
