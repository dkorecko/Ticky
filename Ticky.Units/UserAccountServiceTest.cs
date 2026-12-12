using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ticky.Base.DTOs;
using Ticky.Internal.Data;
using AppConstants = Ticky.Base.Constants;

namespace Ticky.Units;

/// <summary>Runs UserAccountService with real Identity services against an in-memory SQLite database.</summary>
public class UserAccountServiceTest
{
    private const string PASSWORD = "secret1";
    private const string NEW_PASSWORD = "brand-new-1";

    private static readonly byte[] PNG_BYTES = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="
    );

    private SqliteConnection _connection = null!;
    private ServiceProvider _provider = null!;
    private UserAccountService _service = null!;
    private bool _wasOffline;
    private HashSet<string> _existingImages = [];

    private int _adminId;
    private int _userId;

    [SetUp]
    public async Task Setup()
    {
        _wasOffline = AppConstants.FULLY_OFFLINE;
        AppConstants.FULLY_OFFLINE = false;
        Directory.CreateDirectory(AppConstants.SAVE_UPLOADED_IMAGES_PATH);
        _existingImages = [.. Directory.GetFiles(AppConstants.SAVE_UPLOADED_IMAGES_PATH)];

        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<DataContext>(options => options.UseSqlite(_connection));
        // The same rules as Program.cs.
        services
            .AddIdentityCore<User>(options =>
            {
                options.Password.RequiredLength = 6;
                options.Password.RequireDigit = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole<int>>()
            .AddEntityFrameworkStores<DataContext>();
        services.AddScoped(_ => new AvatarService(new HttpClient(new StubAvatarHandler())));
        _provider = services.BuildServiceProvider();

        _service = new UserAccountService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UserAccountService>.Instance
        );

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<DataContext>().Database.EnsureCreated();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        _adminId = await CreateUserAsync(userManager, "Admin", "admin@test.com");
        await userManager.AddClaimAsync(
            (await userManager.FindByIdAsync(_adminId.ToString()))!,
            new Claim(ClaimTypes.Role, AppConstants.Roles.Admin)
        );
        _userId = await CreateUserAsync(userManager, "Jane Doe", "jane@test.com");
    }

    [TearDown]
    public void TearDown()
    {
        AppConstants.FULLY_OFFLINE = _wasOffline;
        _provider.Dispose();
        _connection.Dispose();

        foreach (var file in Directory.GetFiles(AppConstants.SAVE_UPLOADED_IMAGES_PATH).Except(_existingImages))
            File.Delete(file);
    }

    // Admin: editing users

    [Test]
    public async Task UpdateUser_NameOnly_KeepsPasswordAndSignIns()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Smith", null, "jane@test.com", null, true);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.DisplayNameChanged, Is.True);
            Assert.That(result.PasswordChanged, Is.False);
            Assert.That(after.DisplayName, Is.EqualTo("Jane Smith"));
            Assert.That(after.NeedsNewCredentials, Is.False);
            Assert.That(after.SecurityStamp, Is.EqualTo(before.SecurityStamp));
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_NewEmail_ChangesUserNameAlongWithIt()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "  Jane.New@Test.com ", null, true);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.EmailChanged, Is.True);
            Assert.That(after.Email, Is.EqualTo("Jane.New@Test.com"));
            Assert.That(after.UserName, Is.EqualTo("Jane.New@Test.com"));
            Assert.That(after.NormalizedEmail, Is.EqualTo("JANE.NEW@TEST.COM"));
            Assert.That(after.NormalizedUserName, Is.EqualTo("JANE.NEW@TEST.COM"));
            Assert.That(after.EmailConfirmed, Is.True);
            Assert.That(after.SecurityStamp, Is.EqualTo(before.SecurityStamp));
            Assert.That((await FindByNameAsync("jane.new@test.com"))?.Id, Is.EqualTo(_userId));
        });
    }

    [TestCase("admin@test.com")]
    [TestCase(" ADMIN@Test.com ")]
    public async Task UpdateUser_EmailOfAnotherUser_IsRefusedAndNothingIsSaved(string email)
    {
        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Smith", null, email, null, true);
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
            Assert.That(after.Email, Is.EqualTo("jane@test.com"));
            Assert.That(after.DisplayName, Is.EqualTo("Jane Doe"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task UpdateUser_NewPassword_ReplacesItAndAsksForAChangeOnlyWhenRequested(bool requireChange)
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, requireChange);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.PasswordChanged, Is.True);
            Assert.That(after.NeedsNewCredentials, Is.EqualTo(requireChange));
            Assert.That(after.SecurityStamp, Is.Not.EqualTo(before.SecurityStamp));
            Assert.That(await PasswordWorksAsync(_userId, NEW_PASSWORD), Is.True);
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.False);
        });
    }

    [Test]
    public async Task UpdateUser_TooShortPassword_IsRefusedOnThatFieldAndNothingIsSaved()
    {
        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Smith", null, "jane@test.com", "abc", true);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.NewPassword }));
            Assert.That(after.DisplayName, Is.EqualTo("Jane Doe"));
            Assert.That(after.NeedsNewCredentials, Is.False);
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_NewPassword_EndsALockoutAndForgetsFailedAttempts()
    {
        await LockOutAsync(_userId);
        Assert.That(await IsLockedOutAsync(_userId), Is.True);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(await IsLockedOutAsync(_userId), Is.False);
            Assert.That(after.LockoutEnd, Is.Null);
            Assert.That(after.AccessFailedCount, Is.Zero);
        });
    }

    [Test]
    public async Task UpdateUser_WithoutNewPassword_KeepsALockout()
    {
        await LockOutAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Smith", null, "jane@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(await IsLockedOutAsync(_userId), Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_RefusedNewPassword_KeepsALockout()
    {
        await LockOutAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", "abc", true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(await IsLockedOutAsync(_userId), Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_NewPassword_RevokesTheUsersActiveTokensOnly()
    {
        var active = await AddApiTokenAsync(_userId, expiresAt: DateTime.Now.AddDays(7));
        var neverExpires = await AddApiTokenAsync(_userId);
        var expired = await AddApiTokenAsync(_userId, expiresAt: DateTime.Now.AddDays(-1));
        var revokedEarlier = DateTime.Now.AddDays(-2);
        var alreadyRevoked = await AddApiTokenAsync(_userId, revokedAt: revokedEarlier);
        var someoneElses = await AddApiTokenAsync(_adminId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That((await GetApiTokenAsync(active)).RevokedAt, Is.Not.Null);
            Assert.That((await GetApiTokenAsync(neverExpires)).RevokedAt, Is.Not.Null);
            Assert.That((await GetApiTokenAsync(expired)).RevokedAt, Is.Null);
            Assert.That((await GetApiTokenAsync(alreadyRevoked)).RevokedAt, Is.EqualTo(revokedEarlier));
            Assert.That((await GetApiTokenAsync(someoneElses)).RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateUser_WithoutNewPassword_KeepsTokens()
    {
        var token = await AddApiTokenAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Smith", null, "jane.new@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That((await GetApiTokenAsync(token)).RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateUser_RefusedNewPassword_KeepsTokens()
    {
        var token = await AddApiTokenAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", "abc", true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That((await GetApiTokenAsync(token)).RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateUser_NewPasswordWithTakenEmail_KeepsTokensBecauseNothingIsSaved()
    {
        var token = await AddApiTokenAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "admin@test.com", NEW_PASSWORD, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.True);
            Assert.That((await GetApiTokenAsync(token)).RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task UpdateUser_Self_CanChangeNameAndEmailButNotPassword()
    {
        var before = await GetUserAsync(_adminId);

        var passwordResult = await _service.UpdateUserAsync(_adminId, _adminId, "Admin", null, "admin@test.com", NEW_PASSWORD, true);
        var result = await _service.UpdateUserAsync(_adminId, _adminId, "Boss", null, "boss@test.com", null, true);
        var after = await GetUserAsync(_adminId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(passwordResult), Is.EqualTo(new[] { UserAccountField.NewPassword }));
            Assert.That(result.Succeeded, Is.True);
            Assert.That(after.UserName, Is.EqualTo("boss@test.com"));
            Assert.That(after.NeedsNewCredentials, Is.False);
            Assert.That(after.SecurityStamp, Is.EqualTo(before.SecurityStamp));
            Assert.That(await PasswordWorksAsync(_adminId, PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_ByNonAdmin_IsRefused()
    {
        var result = await _service.UpdateUserAsync(_userId, _adminId, "Hacked", null, "admin@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.General }));
            Assert.That((await GetUserAsync(_adminId)).DisplayName, Is.EqualTo("Admin"));
        });
    }

    [Test]
    public async Task UpdateUser_NothingChanged_SavesNothing()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.UpdateUserAsync(_adminId, _userId, " Jane Doe ", null, "jane@test.com", "", true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.AnythingChanged, Is.False);
            Assert.That((await GetUserAsync(_userId)).ConcurrencyStamp, Is.EqualTo(before.ConcurrencyStamp));
        });
    }

    [TestCase("   ")]
    [TestCase("Name\nwith a line break")]
    public async Task UpdateUser_UnusableName_IsRefusedOnThatField(string name)
    {
        var result = await _service.UpdateUserAsync(_adminId, _userId, name, null, "jane@test.com", null, true);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.DisplayName }));
    }

    [Test]
    public async Task UpdateUser_TooLongName_IsRefusedButLongestAllowedNameIsSaved()
    {
        var longest = new string('a', AppConstants.Limits.MAX_DISPLAY_NAME_LENGTH);

        var tooLong = await _service.UpdateUserAsync(_adminId, _userId, longest + "a", null, "jane@test.com", null, true);
        var allowed = await _service.UpdateUserAsync(_adminId, _userId, longest, null, "jane@test.com", null, true);

        Assert.Multiple(() =>
        {
            Assert.That(FieldsOf(tooLong), Is.EqualTo(new[] { UserAccountField.DisplayName }));
            Assert.That(allowed.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task UpdateUser_UserWhoseUserNameDrifted_SavingTheSameEmailRepairsIt()
    {
        await SetUserNameDirectlyAsync(_userId, "old@test.com");

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane@test.com"));
        });
    }

    // Admin: creating and deleting users

    [Test]
    public async Task CreateUser_ConfirmsEmailAndAsksForNewCredentials()
    {
        var result = await _service.CreateUserAsync(_adminId, " New Person ", null, " New@Test.com ", PASSWORD);
        var created = await FindByNameAsync("new@test.com");

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(created, Is.Not.Null);
            Assert.That(created!.DisplayName, Is.EqualTo("New Person"));
            Assert.That(created.UserName, Is.EqualTo("New@Test.com"));
            Assert.That(created.Email, Is.EqualTo("New@Test.com"));
            Assert.That(created.EmailConfirmed, Is.True);
            Assert.That(created.NeedsNewCredentials, Is.True);
            Assert.That(AvatarService.IsGenerated(created.ProfilePictureFileName), Is.True);
        });
    }

    [Test]
    public async Task CreateUser_TakenEmail_IsRefusedOnThatField()
    {
        var result = await _service.CreateUserAsync(_adminId, "Someone", null, "JANE@test.com", PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
    }

    [Test]
    public async Task CreateUser_TooShortPassword_IsRefusedOnThatField()
    {
        var result = await _service.CreateUserAsync(_adminId, "Someone", null, "someone@test.com", "abc");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.NewPassword }));
            Assert.That(await FindByNameAsync("someone@test.com"), Is.Null);
        });
    }

    [Test]
    public async Task CreateUser_ByNonAdmin_IsRefused()
    {
        var result = await _service.CreateUserAsync(_userId, "Someone", null, "someone@test.com", PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.General }));
    }

    [Test]
    public async Task DeleteUser_Self_IsRefusedSoTheLastAdminRemains()
    {
        var result = await _service.DeleteUserAsync(_adminId, _adminId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(await _service.GetAdminIdsAsync(), Is.EqualTo(new[] { _adminId }));
        });
    }

    [Test]
    public async Task DeleteUser_OtherUser_DeletesThem()
    {
        var result = await _service.DeleteUserAsync(_adminId, _userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(await FindByNameAsync("jane@test.com"), Is.Null);
        });
    }

    [Test]
    public async Task DeleteUser_ByNonAdmin_IsRefused()
    {
        var result = await _service.DeleteUserAsync(_userId, _adminId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(await FindByNameAsync("admin@test.com"), Is.Not.Null);
        });
    }

    // Self-service: name

    [Test]
    public async Task ChangeDisplayName_TrimsTheName_AndTheSameNameChangesNothing()
    {
        var changed = await _service.ChangeDisplayNameAsync(_userId, "  Jane Smith ");
        var unchanged = await _service.ChangeDisplayNameAsync(_userId, "Jane Smith");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(changed.DisplayNameChanged, Is.True);
            Assert.That(unchanged.Succeeded, Is.True);
            Assert.That(unchanged.DisplayNameChanged, Is.False);
            Assert.That((await GetUserAsync(_userId)).DisplayName, Is.EqualTo("Jane Smith"));
        });
    }

    [Test]
    public async Task ChangeDisplayName_GeneratedAvatar_IsRegenerated()
    {
        await SetAvatarAsync(_userId, AvatarService.GENERATED_FILE_PREFIX + "oldavatr.png");

        await _service.ChangeDisplayNameAsync(_userId, "Jane Smith");
        var avatar = (await GetUserAsync(_userId)).ProfilePictureFileName;

        Assert.Multiple(() =>
        {
            Assert.That(AvatarService.IsGenerated(avatar), Is.True);
            Assert.That(avatar, Is.Not.EqualTo(AvatarService.GENERATED_FILE_PREFIX + "oldavatr.png"));
        });
    }

    [Test]
    public async Task ChangeDisplayName_UploadedAvatar_IsKept()
    {
        await SetAvatarAsync(_userId, "uploaded.png");

        await _service.ChangeDisplayNameAsync(_userId, "Jane Smith");

        Assert.That((await GetUserAsync(_userId)).ProfilePictureFileName, Is.EqualTo("uploaded.png"));
    }

    [Test]
    public async Task ChangeDisplayName_Offline_KeepsGeneratedAvatarBecauseItDoesNotShowTheName()
    {
        AppConstants.FULLY_OFFLINE = true;
        var avatar = AvatarService.GENERATED_FILE_PREFIX + "oldavatr.png";
        await SetAvatarAsync(_userId, avatar);

        await _service.ChangeDisplayNameAsync(_userId, "Jane Smith");

        Assert.That((await GetUserAsync(_userId)).ProfilePictureFileName, Is.EqualTo(avatar));
    }

    // Self-service: e-mail

    [Test]
    public async Task ChangeEmail_WrongCurrentPassword_IsRefusedOnThatField()
    {
        var result = await _service.ChangeEmailAsync(_userId, "wrong-password", "jane.new@test.com");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.CurrentPassword }));
            Assert.That((await GetUserAsync(_userId)).Email, Is.EqualTo("jane@test.com"));
        });
    }

    [Test]
    public async Task ChangeEmail_SameAddress_IsRefusedOnTheEmailField()
    {
        var result = await _service.ChangeEmailAsync(_userId, PASSWORD, " jane@test.com ");

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
    }

    [Test]
    public async Task ChangeEmail_OnlyCaseDiffers_IsSaved()
    {
        var result = await _service.ChangeEmailAsync(_userId, PASSWORD, "Jane@Test.com");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.EmailChanged, Is.True);
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("Jane@Test.com"));
        });
    }

    [Test]
    public async Task ChangeEmail_TakenAddress_IsRefusedOnTheEmailField()
    {
        var result = await _service.ChangeEmailAsync(_userId, PASSWORD, "admin@test.com");

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
    }

    [Test]
    public async Task ChangeEmail_Valid_ChangesTheSignInNameAndKeepsSignIns()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.ChangeEmailAsync(_userId, PASSWORD, "jane.new@test.com");
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.PasswordChanged, Is.False);
            Assert.That(after.UserName, Is.EqualTo("jane.new@test.com"));
            Assert.That(after.SecurityStamp, Is.EqualTo(before.SecurityStamp));
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.True);
        });
    }

    // Self-service: password

    [Test]
    public async Task ChangePassword_WrongCurrentPassword_IsRefusedOnThatField()
    {
        var result = await _service.ChangePasswordAsync(_userId, "wrong-password", NEW_PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.CurrentPassword }));
    }

    [Test]
    public async Task ChangePassword_SameAsCurrent_IsRefusedOnTheNewPasswordField()
    {
        var result = await _service.ChangePasswordAsync(_userId, PASSWORD, PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.NewPassword }));
    }

    [Test]
    public async Task ChangePassword_Valid_ReplacesItAndEndsExistingSignIns()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.ChangePasswordAsync(_userId, PASSWORD, NEW_PASSWORD);
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.PasswordChanged, Is.True);
            Assert.That(after.SecurityStamp, Is.Not.EqualTo(before.SecurityStamp));
            Assert.That(after.Email, Is.EqualTo("jane@test.com"));
            Assert.That(await PasswordWorksAsync(_userId, NEW_PASSWORD), Is.True);
        });
    }

    /// <summary>People who change their own password keep their tokens: they're the ones who made them.</summary>
    [Test]
    public async Task ChangePassword_KeepsTheUsersTokens()
    {
        var token = await AddApiTokenAsync(_userId);

        var result = await _service.ChangePasswordAsync(_userId, PASSWORD, NEW_PASSWORD);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.PasswordChanged, Is.True);
            Assert.That((await GetApiTokenAsync(token)).RevokedAt, Is.Null);
        });
    }

    // Self-service: credentials that must be replaced

    [Test]
    public async Task SetRequiredCredentials_WhenNotRequired_IsRefused()
    {
        var result = await _service.SetRequiredCredentialsAsync(_userId, await SessionOfAsync(_userId), null, "jane@test.com", NEW_PASSWORD);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.General }));
            Assert.That(await PasswordWorksAsync(_userId, PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task SetRequiredCredentials_SessionFromBeforeAnAdminReset_MustSignInAgain()
    {
        var oldSession = await SessionOfAsync(_userId);
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);

        var result = await _service.SetRequiredCredentialsAsync(_userId, oldSession, null, "jane@test.com", "mine-now-1");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.SignInRequired, Is.True);
            Assert.That(await PasswordWorksAsync(_userId, NEW_PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task SetRequiredCredentials_Valid_SetsEmailAndPasswordWithoutTheCurrentOne()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);

        var result = await _service.SetRequiredCredentialsAsync(_userId, await SessionOfAsync(_userId), null, "jane.own@test.com", "mine-now-1");
        var after = await GetUserAsync(_userId);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(after.NeedsNewCredentials, Is.False);
            Assert.That(after.UserName, Is.EqualTo("jane.own@test.com"));
            Assert.That(await PasswordWorksAsync(_userId, "mine-now-1"), Is.True);
        });
    }

    [Test]
    public async Task SetRequiredCredentials_KeepingTheGivenPassword_IsRefused()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);

        var result = await _service.SetRequiredCredentialsAsync(_userId, await SessionOfAsync(_userId), null, "jane@test.com", NEW_PASSWORD);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.NewPassword }));
            Assert.That((await GetUserAsync(_userId)).NeedsNewCredentials, Is.True);
        });
    }

    // Usernames

    [Test]
    public async Task CreateUser_WithUserNameOnly_HasNoEmailAndSignsInWithTheName()
    {
        var result = await _service.CreateUserAsync(_adminId, "Bob", " bob_1 ", "  ", PASSWORD);
        var created = await FindByNameAsync("BOB_1");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(created, Is.Not.Null);
            Assert.That(created!.UserName, Is.EqualTo("bob_1"));
            Assert.That(created.HasOwnUserName, Is.True);
            Assert.That(created.Email, Is.Null);
            // Unconfirmed accounts with a sign-up code count as unfinished sign-ups.
            Assert.That(created.EmailConfirmed, Is.True);
            Assert.That(await PasswordWorksAsync(created.Id, PASSWORD), Is.True);
        });
    }

    [Test]
    public async Task CreateUser_WithUserNameAndEmail_KeepsThemApart()
    {
        var result = await _service.CreateUserAsync(_adminId, "Bob", "bob", "bob@test.com", PASSWORD);
        var created = await FindByNameAsync("bob");

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(created?.Email, Is.EqualTo("bob@test.com"));
            Assert.That(created?.OwnUserName, Is.EqualTo("bob"));
        });
    }

    [Test]
    public async Task CreateUser_NeitherUserNameNorEmail_IsRefusedOnTheUserNameField()
    {
        var result = await _service.CreateUserAsync(_adminId, "Bob", "", " ", PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
    }

    [TestCase("ab")]
    [TestCase("has space")]
    [TestCase("with@sign")]
    [TestCase("čeština")]
    [TestCase("abcdefghijklmnopqrstuvwxyz0123456")]
    public async Task CreateUser_InvalidUserName_IsRefusedOnThatField(string userName)
    {
        var result = await _service.CreateUserAsync(_adminId, "Bob", userName, "bob@test.com", PASSWORD);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
            Assert.That(await FindByNameAsync("bob@test.com"), Is.Null);
        });
    }

    [Test]
    public async Task CreateUser_TakenUserName_IsRefusedIgnoringCase()
    {
        await _service.CreateUserAsync(_adminId, "Bob", "bob", null, PASSWORD);

        var result = await _service.CreateUserAsync(_adminId, "Other Bob", "BOB", "other@test.com", PASSWORD);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
    }

    [Test]
    public async Task UpdateUser_AddsUserName_AndKeepsTheEmail()
    {
        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That(result.EmailChanged, Is.False);
            Assert.That(after.UserName, Is.EqualTo("jane_d"));
            Assert.That(after.NormalizedUserName, Is.EqualTo("JANE_D"));
            Assert.That(after.Email, Is.EqualTo("jane@test.com"));
        });
    }

    /// <summary>Only a changed address counts as vouched for; an unfinished sign-up stays unfinished otherwise.</summary>
    [Test]
    public async Task UpdateUser_AddingOnlyAUserName_LeavesTheAddressUnconfirmed()
    {
        using (var scope = _provider.CreateScope())
            await scope
                .ServiceProvider.GetRequiredService<DataContext>()
                .Users.Where(x => x.Id == _userId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.EmailConfirmed, false));

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That((await GetUserAsync(_userId)).EmailConfirmed, Is.False);
        });
    }

    [Test]
    public async Task UpdateUser_RemovingTheUserName_LeavesTheAddressUnconfirmed()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);

        using (var scope = _provider.CreateScope())
            await scope
                .ServiceProvider.GetRequiredService<DataContext>()
                .Users.Where(x => x.Id == _userId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.EmailConfirmed, false));

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "", "jane@test.com", null, true);
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(after.UserName, Is.EqualTo("jane@test.com"));
            Assert.That(after.EmailConfirmed, Is.False);
        });
    }

    [Test]
    public async Task UpdateUser_RemovesEmail_WhenThereIsAUserName()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "", null, true);
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.EmailChanged, Is.True);
            Assert.That(after.Email, Is.Null);
            Assert.That(after.NormalizedEmail, Is.Null);
            Assert.That(after.UserName, Is.EqualTo("jane_d"));
        });
    }

    [Test]
    public async Task UpdateUser_RemovesUserName_SoTheEmailIsTheSignInNameAgain()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane@test.com"));
        });
    }

    [Test]
    public async Task UpdateUser_RemovesBoth_IsRefused()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "jane@test.com", null, true);

        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "", "", null, true);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
            Assert.That((await GetUserAsync(_userId)).Email, Is.EqualTo("jane@test.com"));
        });
    }

    /// <summary>The admin's e-mail is their user name, so another account can't take it as its address either.</summary>
    [Test]
    public async Task UpdateUser_EmailOfAnAccountWithUserName_CantBeAnotherAccountsAddress()
    {
        var result = await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", "jane_d", "admin@test.com", null, true);

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
    }

    [Test]
    public async Task ChangeUserName_WrongCurrentPassword_IsRefusedOnThatField()
    {
        var result = await _service.ChangeUserNameAsync(_userId, "wrong-password", "jane_d");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.CurrentPassword }));
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane@test.com"));
        });
    }

    [Test]
    public async Task ChangeUserName_Valid_KeepsTheEmailAndSignIns()
    {
        var before = await GetUserAsync(_userId);

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That(after.UserName, Is.EqualTo("jane_d"));
            Assert.That(after.Email, Is.EqualTo("jane@test.com"));
            Assert.That(after.SecurityStamp, Is.EqualTo(before.SecurityStamp));
        });
    }

    [Test]
    public async Task ChangeUserName_SameName_IsRefusedOnTheUserNameField()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, " jane_d ");

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
    }

    [Test]
    public async Task ChangeUserName_OnlyCaseDiffers_IsSaved()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, "Jane_D");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("Jane_D"));
        });
    }

    [Test]
    public async Task ChangeUserName_Taken_IsRefusedOnTheUserNameField()
    {
        await _service.ChangeUserNameAsync(_adminId, PASSWORD, "boss");

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, "Boss");

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
    }

    [Test]
    public async Task ChangeUserName_RemovingIt_SignsInWithTheEmailAgain()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, "");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.UserNameChanged, Is.True);
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane@test.com"));
        });
    }

    [Test]
    public async Task ChangeUserName_RemovingItWithoutAnEmail_IsRefused()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");
        await _service.ChangeEmailAsync(_userId, PASSWORD, "");

        var result = await _service.ChangeUserNameAsync(_userId, PASSWORD, "");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.UserName }));
            Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane_d"));
        });
    }

    [Test]
    public async Task ChangeEmail_RemovingItWithoutAUserName_IsRefused()
    {
        var result = await _service.ChangeEmailAsync(_userId, PASSWORD, "");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
            Assert.That((await GetUserAsync(_userId)).Email, Is.EqualTo("jane@test.com"));
        });
    }

    [Test]
    public async Task ChangeEmail_WithAUserName_LeavesTheUserNameAlone()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        var changed = await _service.ChangeEmailAsync(_userId, PASSWORD, "jane.new@test.com");
        var afterChange = await GetUserAsync(_userId);
        var removed = await _service.ChangeEmailAsync(_userId, PASSWORD, " ");
        var afterRemoval = await GetUserAsync(_userId);
        var addedAgain = await _service.ChangeEmailAsync(_userId, PASSWORD, "jane@test.com");

        Assert.Multiple(() =>
        {
            Assert.That(changed.EmailChanged, Is.True);
            Assert.That(afterChange.UserName, Is.EqualTo("jane_d"));
            Assert.That(afterChange.Email, Is.EqualTo("jane.new@test.com"));
            Assert.That(removed.EmailChanged, Is.True);
            Assert.That(afterRemoval.Email, Is.Null);
            Assert.That(afterRemoval.UserName, Is.EqualTo("jane_d"));
            Assert.That(addedAgain.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task SetRequiredCredentials_UserNameWithoutEmail_IsSaved()
    {
        await _service.UpdateUserAsync(_adminId, _userId, "Jane Doe", null, "jane@test.com", NEW_PASSWORD, true);

        var result = await _service.SetRequiredCredentialsAsync(_userId, await SessionOfAsync(_userId), "jane_d", "", "mine-now-1");
        var after = await GetUserAsync(_userId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(after.UserName, Is.EqualTo("jane_d"));
            Assert.That(after.Email, Is.Null);
            Assert.That(after.NeedsNewCredentials, Is.False);
        });
    }

    [Test]
    public async Task FindBySignInName_FindsUserNamesAndEmails_IgnoringCaseAndSpaces()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<DataContext>().Users;

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await users.FindBySignInNameAsync(" JANE_D "))?.Id, Is.EqualTo(_userId));
            Assert.That((await users.FindBySignInNameAsync("Jane@Test.com"))?.Id, Is.EqualTo(_userId));
            Assert.That((await users.FindBySignInNameAsync("admin@test.com"))?.Id, Is.EqualTo(_adminId));
            Assert.That(await users.FindBySignInNameAsync("nobody"), Is.Null);
            Assert.That(await users.FindBySignInNameAsync(" "), Is.Null);
        });
    }

    /// <summary>An old account's user name can be an address another account now has; the user name wins.</summary>
    [Test]
    public async Task FindBySignInName_GivesAnAddressToItsOwner_OverAUserNameThatDriftedToIt()
    {
        await _service.ChangeUserNameAsync(_adminId, PASSWORD, "boss");
        await SetUserNameDirectlyAsync(_userId, "admin@test.com");

        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<DataContext>().Users;

        Assert.That((await users.FindBySignInNameAsync(" Admin@Test.com "))?.Id, Is.EqualTo(_adminId));
    }

    [TestCase("copy", "jane@test.com", true, false)]
    [TestCase("jane@test.com", "copy@test.com", false, true)]
    public void Save_RefusedByAUniqueIndex_TellsWhichSignInNameClashed(
        string userName,
        string email,
        bool emailClash,
        bool userNameClash
    )
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>();
        db.Users.Add(new User
        {
            DisplayName = "Copy",
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
        });

        var refused = Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync())!;

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsEmailClash(), Is.EqualTo(emailClash));
            Assert.That(refused.IsUserNameClash(), Is.EqualTo(userNameClash));
        });
    }

    [Test]
    public async Task UserNameEmailSync_LeavesChosenUserNamesAlone()
    {
        await _service.ChangeUserNameAsync(_userId, PASSWORD, "jane_d");

        using (var scope = _provider.CreateScope())
            await UserNameEmailSync.RunAsync(
                scope.ServiceProvider.GetRequiredService<DataContext>(),
                scope.ServiceProvider.GetRequiredService<UserManager<User>>(),
                NullLogger.Instance
            );

        Assert.That((await GetUserAsync(_userId)).UserName, Is.EqualTo("jane_d"));
    }

    // Start-up repair of user names

    [Test]
    public async Task UserNameEmailSync_GivesDriftedAccountsTheirEmailAsUserName_UnlessAnotherAccountHasIt()
    {
        await SetUserNameDirectlyAsync(_userId, "old@test.com");
        using (var scope = _provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var conflicting = await CreateUserAsync(userManager, "Conflict", "conflict@test.com");
            // Drifted to an e-mail that is the admin's user name, as the old admin dialog allowed. Only the admin's
            // user name still has it: addresses are unique.
            var db = scope.ServiceProvider.GetRequiredService<DataContext>();
            await db
                .Users.Where(x => x.Id == _adminId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Email, (string?)null).SetProperty(y => y.NormalizedEmail, (string?)null));
            await db
                .Users.Where(x => x.Id == conflicting)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Email, "admin@test.com").SetProperty(y => y.NormalizedEmail, "ADMIN@TEST.COM"));
        }

        using (var scope = _provider.CreateScope())
            await UserNameEmailSync.RunAsync(
                scope.ServiceProvider.GetRequiredService<DataContext>(),
                scope.ServiceProvider.GetRequiredService<UserManager<User>>(),
                NullLogger.Instance
            );

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await FindByNameAsync("jane@test.com"))?.Id, Is.EqualTo(_userId));
            Assert.That((await FindByNameAsync("conflict@test.com"))?.Email, Is.EqualTo("admin@test.com"));
            Assert.That((await FindByNameAsync("admin@test.com"))?.Id, Is.EqualTo(_adminId));
        });
    }

    // Start-up repair of the lockout flag

    [Test]
    public async Task DataMigrator_TurnsLockoutOnForAccountsThatHaveItOff()
    {
        using (var scope = _provider.CreateScope())
            await scope
                .ServiceProvider.GetRequiredService<DataContext>()
                .Users.Where(x => x.Id == _userId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.LockoutEnabled, false));

        using (var scope = _provider.CreateScope())
            await DataMigrator.Seed(scope.ServiceProvider);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await GetUserAsync(_userId)).LockoutEnabled, Is.True);
            Assert.That((await GetUserAsync(_adminId)).LockoutEnabled, Is.True);
        });
    }

    /// <summary>Adds a token that is active unless told otherwise. Only the hash is stored, so it's a made-up one.</summary>
    private async Task<int> AddApiTokenAsync(int userId, DateTime? expiresAt = null, DateTime? revokedAt = null)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>();
        var token = new ApiToken
        {
            UserId = userId,
            Name = "Script",
            TokenHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            Scope = ApiTokenScope.ReadOnly,
            ExpiresAt = expiresAt,
            RevokedAt = revokedAt,
        };

        db.ApiTokens.Add(token);
        await db.SaveChangesAsync();
        return token.Id;
    }

    private async Task<ApiToken> GetApiTokenAsync(int id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DataContext>().ApiTokens.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private async Task LockOutAsync(int id)
    {
        using var scope = _provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = (await userManager.FindByIdAsync(id.ToString()))!;

        for (var i = 0; i < userManager.Options.Lockout.MaxFailedAccessAttempts; i++)
            await userManager.AccessFailedAsync(user);
    }

    private async Task<bool> IsLockedOutAsync(int id)
    {
        using var scope = _provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return await userManager.IsLockedOutAsync((await userManager.FindByIdAsync(id.ToString()))!);
    }

    // Signing in through OIDC

    [Test]
    public async Task CreateExternalAccount_WithAVerifiedAddress_TakesItAndTheProvidersUserName()
    {
        var (result, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "John Roe", "jroe", "John@Test.com", true));
        var created = await GetUserAsync(user!.Id);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(created.DisplayName, Is.EqualTo("John Roe"));
            Assert.That(created.UserName, Is.EqualTo("jroe"));
            Assert.That(created.Email, Is.EqualTo("John@Test.com"));
            Assert.That(created.EmailConfirmed, Is.True);
            Assert.That(created.PasswordHash, Is.Null);
            Assert.That(created.NeedsNewCredentials, Is.False);
            Assert.That(await LinkedUserAsync("sub-1"), Is.EqualTo(user.Id));
        });
    }

    [Test]
    public async Task CreateExternalAccount_WithAnUnverifiedAddress_LeavesItOut()
    {
        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "John Roe", "jroe", "john@test.com", false));
        var created = await GetUserAsync(user!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(created.Email, Is.Null);
            Assert.That(created.UserName, Is.EqualTo("jroe"));
        });
    }

    /// <summary>An address may be longer than a display name, which the settings would then refuse to save.</summary>
    [Test]
    public async Task CreateExternalAccount_NamedOnlyByALongAddress_GetsADisplayNameThatFits()
    {
        var email = new string('j', 70) + "@test.com";
        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", null, null, email, true));

        Assert.That((await GetUserAsync(user!.Id)).DisplayName, Is.EqualTo(email[..AppConstants.Limits.MAX_DISPLAY_NAME_LENGTH]));
    }

    [Test]
    public async Task CreateExternalAccount_AddressOfAnotherAccount_IsRefusedWithoutLinkingIt()
    {
        var (result, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "Jane", "jane", " JANE@test.com", true));

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(user, Is.Null);
            Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email }));
            Assert.That(await LinkedUserAsync("sub-1"), Is.Null);
        });
    }

    [TestCase("jroe", "jroe2")]
    [TestCase("Jöhn Röe", "John.Roe")]
    [TestCase("john@corp.example", "john2")]
    [TestCase("x", "user2")]
    [TestCase(null, "user2")]
    public async Task CreateExternalAccount_WithoutAnAddress_MakesAFreeUserNameFromTheProviders(string? preferred, string expected)
    {
        await SetUserNameDirectlyAsync(_userId, "jroe");
        await SetUserNameDirectlyAsync(_adminId, "john");

        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", null, preferred, null, false));

        Assert.That((await GetUserAsync(user!.Id)).UserName, Is.EqualTo(expected));
    }

    [Test]
    public async Task CreateExternalAccount_TakenUserNameButAnAddress_SignsInWithTheAddress()
    {
        await SetUserNameDirectlyAsync(_userId, "jroe");

        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", null, "JRoe", "john@test.com", true));
        var created = await GetUserAsync(user!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(created.UserName, Is.EqualTo("john@test.com"));
            // Without a full name, the provider's user name is still the best name to show.
            Assert.That(created.DisplayName, Is.EqualTo("JRoe"));
        });
    }

    [Test]
    public async Task CreateExternalAccount_LoginAlreadyLinked_CreatesNothing()
    {
        await _service.LinkExternalLoginAsync(_userId, Identity("sub-1"));

        var (result, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "John", "jroe", null, false));

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(user, Is.Null);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(await FindByNameAsync("jroe"), Is.Null);
        });
    }

    [Test]
    public async Task LinkExternalLogin_IsRefusedWhenTheLoginOrTheAccountIsLinkedAlready()
    {
        var first = await _service.LinkExternalLoginAsync(_userId, Identity("sub-1"));
        var again = await _service.LinkExternalLoginAsync(_userId, Identity("sub-1"));
        var otherAccount = await _service.LinkExternalLoginAsync(_adminId, Identity("sub-1"));
        var otherLogin = await _service.LinkExternalLoginAsync(_userId, Identity("sub-2"));

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(first, Is.EqualTo(ExternalLinkResult.Linked));
            Assert.That(again, Is.EqualTo(ExternalLinkResult.Linked));
            Assert.That(otherAccount, Is.EqualTo(ExternalLinkResult.LinkedElsewhere));
            Assert.That(otherLogin, Is.EqualTo(ExternalLinkResult.AlreadyLinked));
            Assert.That(await LinkedUserAsync("sub-1"), Is.EqualTo(_userId));
            Assert.That(await LinkedUserAsync("sub-2"), Is.Null);
        });
    }

    [Test]
    public async Task UnlinkExternalLogin_WithAPassword_RemovesTheLink()
    {
        await _service.LinkExternalLoginAsync(_userId, Identity("sub-1"));

        var result = await _service.UnlinkExternalLoginAsync(_userId, AppConstants.Oidc.SCHEME);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(await LinkedUserAsync("sub-1"), Is.Null);
            Assert.That(await _service.GetSignInMethodsAsync(_userId, AppConstants.Oidc.SCHEME), Is.EqualTo(new SignInMethods(true, false)));
        });
    }

    [Test]
    public async Task UnlinkExternalLogin_WithoutAPassword_IsRefused()
    {
        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "John", "jroe", null, false));

        var result = await _service.UnlinkExternalLoginAsync(user!.Id, AppConstants.Oidc.SCHEME);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(await LinkedUserAsync("sub-1"), Is.EqualTo(user.Id));
        });
    }

    [Test]
    public async Task AccountWithoutAPassword_ChangesItsSignInNamesAndSetsOneWithoutTheCurrentPassword()
    {
        var (_, user) = await _service.CreateExternalAccountAsync(Identity("sub-1", "John", "jroe", null, false));

        var email = await _service.ChangeEmailAsync(user!.Id, string.Empty, "john@test.com");
        var userName = await _service.ChangeUserNameAsync(user.Id, string.Empty, "johnny");
        var password = await _service.ChangePasswordAsync(user.Id, string.Empty, NEW_PASSWORD);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(email.Succeeded && userName.Succeeded && password.Succeeded, Is.True);
            Assert.That((await GetUserAsync(user.Id)).UserName, Is.EqualTo("johnny"));
            Assert.That(await PasswordWorksAsync(user.Id, NEW_PASSWORD), Is.True);
            // From now on the password protects these changes.
            Assert.That(FieldsOf(await _service.ChangeUserNameAsync(user.Id, string.Empty, "john")), Is.EqualTo(new[] { UserAccountField.CurrentPassword }));
        });
    }

    [Test]
    public async Task ChangeEmail_InvalidAddressAndNoCurrentPassword_ShowsBothErrors()
    {
        var result = await _service.ChangeEmailAsync(_userId, string.Empty, "not-an-address");

        Assert.That(FieldsOf(result), Is.EqualTo(new[] { UserAccountField.Email, UserAccountField.CurrentPassword }));
    }

    private static ExternalIdentity Identity(
        string key,
        string? name = "John Roe",
        string? preferredUserName = null,
        string? email = null,
        bool emailVerified = false
    ) => new(AppConstants.Oidc.SCHEME, key, name, preferredUserName, email, emailVerified);

    private async Task<int?> LinkedUserAsync(string key)
    {
        using var scope = _provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return (await userManager.FindByLoginAsync(AppConstants.Oidc.SCHEME, key))?.Id;
    }

    private static UserAccountField[] FieldsOf(UserAccountResult result) =>
        result.Errors.Select(x => x.Field).Distinct().ToArray();

    private static async Task<int> CreateUserAsync(UserManager<User> userManager, string name, string email)
    {
        var user = new User { DisplayName = name, UserName = email, Email = email, EmailConfirmed = true };
        var result = await userManager.CreateAsync(user, PASSWORD);
        Assert.That(result.Succeeded, Is.True, string.Join(", ", result.Errors.Select(x => x.Description)));
        return user.Id;
    }

    private async Task<User> GetUserAsync(int id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DataContext>().Users.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private async Task<User?> FindByNameAsync(string userName)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<User>>().FindByNameAsync(userName);
    }

    private async Task<bool> PasswordWorksAsync(int id, string password)
    {
        using var scope = _provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return await userManager.CheckPasswordAsync((await userManager.FindByIdAsync(id.ToString()))!, password);
    }

    /// <summary>The claims a sign-in made right now would carry.</summary>
    private async Task<ClaimsPrincipal> SessionOfAsync(int id)
    {
        using var scope = _provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var factory = scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<User>>();
        return await factory.CreateAsync((await userManager.FindByIdAsync(id.ToString()))!);
    }

    private async Task SetAvatarAsync(int id, string fileName)
    {
        using var scope = _provider.CreateScope();
        await scope
            .ServiceProvider.GetRequiredService<DataContext>()
            .Users.Where(x => x.Id == id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProfilePictureFileName, fileName));
    }

    /// <summary>Changes only the user name, like the old admin dialog changed only the e-mail.</summary>
    private async Task SetUserNameDirectlyAsync(int id, string userName)
    {
        using var scope = _provider.CreateScope();
        await scope
            .ServiceProvider.GetRequiredService<DataContext>()
            .Users.Where(x => x.Id == id)
            .ExecuteUpdateAsync(x =>
                x.SetProperty(y => y.UserName, userName).SetProperty(y => y.NormalizedUserName, userName.ToUpperInvariant())
            );
    }

    private class StubAvatarHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PNG_BYTES) });
    }
}
