namespace Ticky.Base.Models;

public class UserNameChangeModel
{
    [Display(Name = "New username")]
    [UserName]
    public string NewUserName { get; set; } = string.Empty;

    // Required only for accounts with a password, which UserAccountService checks: those made by signing in through
    // OIDC have none.
    [Display(Name = "Current password")]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;
}
