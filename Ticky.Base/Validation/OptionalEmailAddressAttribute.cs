namespace Ticky.Base.Validation;

/// <summary>
/// <see cref="EmailAddressAttribute"/> for a field that may be left empty. Blazor binds an empty field as an empty
/// string, which <see cref="EmailAddressAttribute"/> refuses; it only lets null through.
/// </summary>
public class OptionalEmailAddressAttribute() : ValidationAttribute("The {0} field is not a valid e-mail address.")
{
    private static readonly EmailAddressAttribute Inner = new();

    public override bool IsValid(object? value) =>
        value is not string address || string.IsNullOrWhiteSpace(address) || Inner.IsValid(address);
}
