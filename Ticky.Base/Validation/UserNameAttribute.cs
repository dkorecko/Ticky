using System.Text.RegularExpressions;
using Ticky.Base.Entities;

namespace Ticky.Base.Validation;

/// <summary>
/// A user name someone chose to sign in with. Empty passes, since a user name is optional when there is an e-mail
/// address; whether one of the two is set is checked when saving.
/// </summary>
public partial class UserNameAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        var userName = value as string;

        if (string.IsNullOrWhiteSpace(userName))
            return ValidationResult.Success;

        return Check(userName.Trim()) is { } error ? new ValidationResult(error, [validationContext.MemberName!]) : null;
    }

    /// <summary>Why the trimmed <paramref name="userName"/> can't be used, or null when it can.</summary>
    public static string? Check(string userName)
    {
        if (userName.Length < Constants.Limits.MIN_USER_NAME_LENGTH)
            return $"The username has to be at least {Constants.Limits.MIN_USER_NAME_LENGTH} characters long.";

        if (userName.Length > Constants.Limits.MAX_USER_NAME_LENGTH)
            return $"The username can be at most {Constants.Limits.MAX_USER_NAME_LENGTH} characters long.";

        if (!Pattern().IsMatch(userName))
            return "The username can only contain letters without accents, digits, dots, dashes and underscores.";

        return null;
    }

    [GeneratedRegex(User.USER_NAME_PATTERN)]
    private static partial Regex Pattern();
}
