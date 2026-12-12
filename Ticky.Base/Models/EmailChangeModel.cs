namespace Ticky.Base.Models;

public class EmailChangeModel
{
    [Display(Name = "New email address")]
    [OptionalEmailAddress]
    [StringLength(Constants.Limits.MAX_EMAIL_LENGTH, ErrorMessage = "The email address can be at most {1} characters long.")]
    public string NewEmail { get; set; } = string.Empty;

    // Required only for accounts with a password, which UserAccountService checks: those made by signing in through
    // OIDC have none.
    [Display(Name = "Current password")]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;
}
