namespace Ticky.Base.DTOs;

/// <summary>Who an OpenID Connect provider says signed in, as far as Ticky uses it.</summary>
/// <param name="Provider">The provider the login is stored under.</param>
/// <param name="Key">The person's ID at the provider, which never changes, unlike their name or address.</param>
/// <param name="Name">The full name, if the provider shares it.</param>
/// <param name="PreferredUserName">The user name at the provider, if it shares one.</param>
/// <param name="Email">The e-mail address, if the provider shares one.</param>
/// <param name="EmailVerified">Whether the provider checked that the address belongs to the person.</param>
public record ExternalIdentity(
    string Provider,
    string Key,
    string? Name,
    string? PreferredUserName,
    string? Email,
    bool EmailVerified
);

/// <summary>How someone can sign in to their account, shown in their settings.</summary>
public record SignInMethods(bool HasPassword, bool HasExternalLogin);

/// <summary>How linking a login at the provider to an account went.</summary>
public enum ExternalLinkResult
{
    Linked,

    /// <summary>The login is linked to another account.</summary>
    LinkedElsewhere,

    /// <summary>The account is linked to another login at the same provider.</summary>
    AlreadyLinked,

    Failed,
}
