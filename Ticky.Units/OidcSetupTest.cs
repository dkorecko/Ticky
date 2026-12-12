using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ticky.Web.Auth;
using BaseConstants = Ticky.Base.Constants;

namespace Ticky.Units;

/// <summary>How the <c>OIDC_*</c> settings turn into the provider Ticky signs people in through.</summary>
public class OidcSetupTest
{
    private const string AUTHORITY = "https://id.example.com";

    private (bool Enabled, string Authority, string DisplayName, bool CreateAccounts, bool HidePasswordSignIn) _constants;

    // The settings are kept in Constants, which the other tests read too.
    [SetUp]
    public void SaveConstants() =>
        _constants = (
            BaseConstants.Oidc.ENABLED,
            BaseConstants.Oidc.AUTHORITY,
            BaseConstants.Oidc.DISPLAY_NAME,
            BaseConstants.Oidc.CREATE_ACCOUNTS,
            BaseConstants.Oidc.HIDE_PASSWORD_SIGN_IN
        );

    [TearDown]
    public void RestoreConstants() =>
        (
            BaseConstants.Oidc.ENABLED,
            BaseConstants.Oidc.AUTHORITY,
            BaseConstants.Oidc.DISPLAY_NAME,
            BaseConstants.Oidc.CREATE_ACCOUNTS,
            BaseConstants.Oidc.HIDE_PASSWORD_SIGN_IN
        ) = _constants;

    [Test]
    public void NoSettings_LeaveItOff()
    {
        var services = Configure(new());

        Assert.Multiple(() =>
        {
            Assert.That(BaseConstants.Oidc.ENABLED, Is.False);
            Assert.That(services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(BaseConstants.Oidc.SCHEME).ClientId, Is.Null);
        });
    }

    /// <summary>Half a configuration stops Ticky from starting, rather than leaving people with a button that can't work.</summary>
    [TestCase("OIDC_AUTHORITY", AUTHORITY)]
    [TestCase("OIDC_CLIENT_ID", "ticky")]
    public void OnlyOneOfAuthorityAndClientId_StopsTheStart(string key, string value)
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => Configure(new() { [key] = value }), Throws.InvalidOperationException.With.Message.Contains("OIDC_AUTHORITY and OIDC_CLIENT_ID"));
            Assert.That(BaseConstants.Oidc.ENABLED, Is.False);
        });
    }

    [Test]
    public void Settings_ConfigureTheProvider()
    {
        var options = Options(new() { ["OIDC_DISPLAY_NAME"] = "Pocket ID", ["OIDC_CREATE_ACCOUNTS"] = "false" });

        Assert.Multiple(() =>
        {
            Assert.That(BaseConstants.Oidc.ENABLED, Is.True);
            Assert.That(BaseConstants.Oidc.DISPLAY_NAME, Is.EqualTo("Pocket ID"));
            Assert.That(BaseConstants.Oidc.CREATE_ACCOUNTS, Is.False);
            Assert.That(options.Authority, Is.EqualTo(AUTHORITY));
            Assert.That(options.ClientId, Is.EqualTo("ticky"));
            Assert.That(options.ClientSecret, Is.Null);
            Assert.That(options.UsePkce, Is.True);
            Assert.That(options.Scope, Is.EquivalentTo(new[] { "openid", "profile", "email" }));
            Assert.That(options.BackchannelTimeout, Is.EqualTo(OidcSetup.BACKCHANNEL_TIMEOUT));
        });
    }

    /// <summary>Without openid the provider signs no one in, so leaving it out of the scopes can't break signing in.</summary>
    [TestCase("profile email", new[] { "openid", "profile", "email" })]
    [TestCase("openid  email groups openid", new[] { "openid", "email", "groups" })]
    public void Scopes_AlwaysIncludeOpenId(string scopes, string[] expected) =>
        Assert.That(Options(new() { ["OIDC_SCOPES"] = scopes }).Scope, Is.EquivalentTo(expected));

    /// <summary>
    /// MySQL compares the column without regard to case or accents, so IDs that differ only in those must still give
    /// keys that differ in more.
    /// </summary>
    [Test]
    public void LoginKey_TellsApartIdsDifferingInCaseOrAccents_AndFitsTheColumn()
    {
        var key = OidcSetup.LoginKey(AUTHORITY, "AbC");

        Assert.Multiple(() =>
        {
            Assert.That(OidcSetup.LoginKey(AUTHORITY, "AbC"), Is.EqualTo(key), "the same person gets the same key every time");
            Assert.That(key, Is.EqualTo(key.ToLowerInvariant()).And.StartsWith("sha256:"));
            Assert.That(OidcSetup.LoginKey(AUTHORITY, "abc"), Is.Not.EqualTo(key).IgnoreCase);
            Assert.That(OidcSetup.LoginKey(AUTHORITY, "ÄbC"), Is.Not.EqualTo(key).IgnoreCase);
            Assert.That(OidcSetup.LoginKey("https://other.example.com", "AbC"), Is.Not.EqualTo(key));
            Assert.That(OidcSetup.LoginKey(AUTHORITY, new string('x', 1000)), Has.Length.LessThanOrEqualTo(255));
        });
    }

    private static OpenIdConnectOptions Options(Dictionary<string, string?> settings)
    {
        settings.TryAdd("OIDC_AUTHORITY", AUTHORITY);
        settings.TryAdd("OIDC_CLIENT_ID", "ticky");
        return Configure(settings).GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(BaseConstants.Oidc.SCHEME);
    }

    private static ServiceProvider Configure(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication().AddOidc(configuration);
        return services.BuildServiceProvider();
    }
}
