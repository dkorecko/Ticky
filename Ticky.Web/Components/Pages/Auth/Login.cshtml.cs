using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;
using Ticky.Web.Auth;

namespace Ticky.Web.Pages.Auth;

public class LoginModel : PageModel
{
    private readonly SignInManager<User> _signInManager;
    private readonly int _lockoutMinutes;

    [BindProperty]
    public InputModel Input { get; set; } = new();
    public string ReturnUrl { get; set; } = string.Empty;

    /// <summary>The user was signed out because their password changed.</summary>
    public bool PasswordChanged { get; set; }

    /// <summary>The page that confirms the e-mail address, set when the sign-up of the account isn't finished.</summary>
    public string? ConfirmMailUrl { get; set; }

    public LoginModel(SignInManager<User> signInManager, IOptions<IdentityOptions> identityOptions)
    {
        _signInManager = signInManager;
        _lockoutMinutes = (int)Math.Ceiling(identityOptions.Value.Lockout.DefaultLockoutTimeSpan.TotalMinutes);
    }

    /// <summary>Why signing in through the OIDC provider didn't work, when it was just tried.</summary>
    public string? ExternalError { get; set; }

    /// <summary>Whether the password form is shown right away, rather than tucked away behind the provider's button.</summary>
    public bool ShowPasswordSignIn => !Constants.Oidc.ENABLED || !Constants.Oidc.HIDE_PASSWORD_SIGN_IN || Request.HasFormContentType;

    public IActionResult OnGet(string? returnUrl = null, bool passwordChanged = false, string? externalError = null)
    {
        ReturnUrl = returnUrl ?? Url.Content("~/");
        PasswordChanged = passwordChanged;
        ExternalError = ExternalSignInError.Message(externalError);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        // The provider's button on the page shown again after a failed attempt still goes back there.
        ReturnUrl = returnUrl ?? Url.Content("~/");

        if (ModelState.IsValid)
        {
            // Keyboards and autofill like to add a space, which would make the name not match; the lookup trims it.
            var user = await _signInManager.UserManager.Users.FindBySignInNameAsync(Input.UserName);
            var result = user is null
                ? SignInResult.Failed
                : await _signInManager.PasswordSignInAsync(user, Input.Password, true, lockoutOnFailure: true);

            if (result.Succeeded)
                return LocalRedirect(returnUrl ?? Url.Content("~/"));
            else if (result.IsLockedOut)
                ModelState.AddModelError(
                    $"{nameof(Input)}.{nameof(Input.UserName)}",
                    $"Too many failed sign-in attempts. Please try again in {_lockoutMinutes} minutes."
                );
            else if (result.IsNotAllowed)
            {
                // Only reached with the right password, see SignUpAwareSignInManager. Unfinished sign-ups always have
                // an address: it is what they wait to confirm.
                ConfirmMailUrl = $"/auth/confirmmail?email={Uri.EscapeDataString(user!.Email ?? string.Empty)}";
                ModelState.AddModelError(
                    $"{nameof(Input)}.{nameof(Input.UserName)}",
                    "Your sign-up isn't finished. Please confirm your e-mail address with the code we sent you first."
                );
            }
            else
                ModelState.AddModelError(
                    $"{nameof(Input)}.{nameof(Input.UserName)}",
                    "The provided username/password combination does not exist."
                );
        }

        return Page();
    }

    public class InputModel
    {
        [Required(ErrorMessage = "Enter your username or e-mail address.")]
        [Display(Name = "Username or e-mail address", Prompt = "jdoe or sample@email.com")]
        public string UserName { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        [Display(Name = "Password", Prompt = "●●●●●●●●●●●")]
        public string Password { get; set; } = string.Empty;
    }
}
