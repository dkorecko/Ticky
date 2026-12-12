namespace Ticky.Base.Models;

public class UserNameChangeModel
{
    [Display(Name = "New username")]
    [UserName]
    public string NewUserName { get; set; } = string.Empty;

    [Display(Name = "Current password")]
    [Required]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;
}
