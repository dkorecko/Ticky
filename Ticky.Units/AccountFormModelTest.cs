using System.ComponentModel.DataAnnotations;
using Ticky.Base.Models;

namespace Ticky.Units;

/// <summary>The checks the account forms run in the browser before anything is sent.</summary>
public class AccountFormModelTest
{
    /// <summary>Blazor binds an empty field as an empty string, which [EmailAddress] alone would refuse.</summary>
    [Test]
    public void EmptyEmail_PassesWhereItIsOptional()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Errors(new UserModel { DisplayName = "Bob", UserName = "bob", Password = "secret1", ConfirmPassword = "secret1" }), Is.Empty);
            Assert.That(Errors(new EditUserModel { DisplayName = "Bob", UserName = "bob" }), Is.Empty);
            Assert.That(Errors(new RequiredCredentialsModel { UserName = "bob", NewPassword = "secret1", ConfirmNewPassword = "secret1" }), Is.Empty);
            Assert.That(Errors(new EmailChangeModel { CurrentPassword = "secret1" }), Is.Empty);
        });
    }

    [Test]
    public void InvalidEmail_IsStillRefused() =>
        Assert.That(Errors(new EmailChangeModel { NewEmail = "not-an-address", CurrentPassword = "secret1" }), Is.EqualTo(new[] { nameof(EmailChangeModel.NewEmail) }));

    [TestCase("", true)]
    [TestCase("bob.tester_1-a", true)]
    [TestCase("ab", false)]
    [TestCase("bob@test.com", false)]
    [TestCase("bob tester", false)]
    public void UserName_FollowsTheSameRulesAsSaving(string userName, bool valid) =>
        Assert.That(Errors(new UserNameChangeModel { NewUserName = userName, CurrentPassword = "secret1" }), valid ? Is.Empty : Is.EqualTo(new[] { nameof(UserNameChangeModel.NewUserName) }));

    private static string[] Errors(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results.SelectMany(x => x.MemberNames).Distinct().ToArray();
    }
}
