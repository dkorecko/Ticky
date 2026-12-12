using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ticky.E2E;

/// <summary>
/// A stand-in OpenID Connect provider, with the endpoints Ticky uses: whoever the test picks as
/// <see cref="NextPerson"/> is signed in right away, without a page of its own.
/// </summary>
public sealed class FakeOidcProvider : IAsyncDisposable
{
    public const string CLIENT_ID = "ticky";
    public const string CLIENT_SECRET = "ticky-secret";
    private const string KEY_ID = "test-key";

    private readonly RSA _key = RSA.Create(2048);
    private readonly ConcurrentDictionary<string, Grant> _codes = new();
    private readonly ConcurrentDictionary<string, Person> _accessTokens = new();
    private readonly WebApplication _app;

    /// <summary>The port Kestrel picked when it started.</summary>
    public int Port { get; private set; }

    public string Authority => $"http://127.0.0.1:{Port}";

    /// <summary>Who signs in next. Null makes the provider send the person back refused, as when they cancel.</summary>
    public Person? NextPerson { get; set; }

    /// <summary>
    /// Makes the next sign-in stop on a page with a "Continue" link back to Ticky, rather than return right away.
    /// </summary>
    public bool PauseNextReturn { get; set; }

    /// <summary>How many sign-ins were started here.</summary>
    public int Authorizations => _authorizations;

    private int _authorizations;

    /// <summary>The settings that make Ticky use this provider.</summary>
    public Dictionary<string, string> Settings =>
        new()
        {
            ["OIDC_AUTHORITY"] = Authority,
            ["OIDC_CLIENT_ID"] = CLIENT_ID,
            ["OIDC_CLIENT_SECRET"] = CLIENT_SECRET,
            ["OIDC_DISPLAY_NAME"] = "Test ID",
        };

    public record Person(string Subject, string? Name, string? UserName, string? Email, bool EmailVerified = true);

    private record Grant(Person Person, string ClientId, string RedirectUri, string? Nonce, string? CodeChallenge);

    private FakeOidcProvider()
    {
        var builder = WebApplication.CreateSlimBuilder();
        // Kestrel picks a free port itself, so nothing else can take it in between.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();

        _app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = Authority,
            ["authorization_endpoint"] = $"{Authority}/authorize",
            ["token_endpoint"] = $"{Authority}/token",
            ["userinfo_endpoint"] = $"{Authority}/userinfo",
            ["jwks_uri"] = $"{Authority}/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
        }));

        _app.MapGet("/jwks", () =>
        {
            var parameters = _key.ExportParameters(false);

            return Results.Json(new
            {
                keys = new[]
                {
                    new { kty = "RSA", use = "sig", alg = "RS256", kid = KEY_ID, n = Base64Url(parameters.Modulus!), e = Base64Url(parameters.Exponent!) },
                },
            });
        });

        _app.MapGet("/authorize", Authorize);
        _app.MapPost("/token", TokenAsync);
        _app.MapGet("/userinfo", UserInfo);
    }

    public static async Task<FakeOidcProvider> StartAsync()
    {
        var provider = new FakeOidcProvider();

        try
        {
            await provider._app.StartAsync();
            provider.Port = new Uri(provider._app.Urls.Single()).Port;
            return provider;
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    private IResult Authorize(HttpRequest request)
    {
        Interlocked.Increment(ref _authorizations);
        var query = request.Query;
        var redirectUri = query["redirect_uri"].ToString();
        var state = Uri.EscapeDataString(query["state"].ToString());

        if (NextPerson is not { } person)
            return Results.Redirect($"{redirectUri}?error=access_denied&state={state}");

        var code = RandomToken();
        _codes[code] = new(person, query["client_id"].ToString(), redirectUri, query["nonce"], query["code_challenge"]);
        var back = $"{redirectUri}?code={code}&state={state}";

        if (!PauseNextReturn)
            return Results.Redirect(back);

        PauseNextReturn = false;
        return Results.Content($"<a id=\"continue\" href=\"{System.Net.WebUtility.HtmlEncode(back)}\">Continue</a>", "text/html");
    }

    private async Task<IResult> TokenAsync(HttpRequest request)
    {
        var form = await request.ReadFormAsync();

        if (!_codes.TryRemove(form["code"].ToString(), out var grant)
            || form["client_id"] != grant.ClientId
            || form["client_secret"] != CLIENT_SECRET
            || form["redirect_uri"] != grant.RedirectUri
            || grant.CodeChallenge != Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))))
            return Results.Json(new { error = "invalid_grant" }, statusCode: 400);

        var accessToken = RandomToken();
        _accessTokens[accessToken] = grant.Person;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var claims = Claims(grant.Person);
        claims["iss"] = Authority;
        claims["aud"] = grant.ClientId;
        claims["iat"] = now;
        claims["exp"] = now + 300;
        claims["at_hash"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken))[..16]);

        if (grant.Nonce is not null)
            claims["nonce"] = grant.Nonce;

        return Results.Json(new
        {
            access_token = accessToken,
            token_type = "Bearer",
            expires_in = 300,
            id_token = Sign(claims),
        });
    }

    private IResult UserInfo(HttpRequest request)
    {
        var token = request.Headers.Authorization.ToString().Replace("Bearer ", string.Empty);
        return _accessTokens.TryGetValue(token, out var person) ? Results.Json(Claims(person)) : Results.Unauthorized();
    }

    private static Dictionary<string, object> Claims(Person person)
    {
        var claims = new Dictionary<string, object> { ["sub"] = person.Subject };

        if (person.Name is not null)
            claims["name"] = person.Name;

        if (person.UserName is not null)
            claims["preferred_username"] = person.UserName;

        if (person.Email is not null)
        {
            claims["email"] = person.Email;
            claims["email_verified"] = person.EmailVerified;
        }

        return claims;
    }

    private string Sign(Dictionary<string, object> claims)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT", kid = KEY_ID }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signature = _key.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string RandomToken() => Base64Url(RandomNumberGenerator.GetBytes(24));

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _app.DisposeAsync();
        }
        finally
        {
            _key.Dispose();
        }
    }
}
