using Devity.Mailing;
using Devity.NETCore.MailKit.Infrastructure.Internal;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption;
using Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption.ConfigurationModel;
using Scalar.AspNetCore;
using Ticky.Web.Auth;
using Ticky.Web.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages().WithRazorPagesRoot("/Components/Pages");
builder
    .Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DetailedErrors = builder.Environment.IsDevelopment();
    });

builder.Services.AddDbContextFactory<DataContext>(options =>
{
    var connectionString =
#if DEBUG
        builder.Configuration.GetConnectionString("Development")
#else
        builder.Configuration.GetConnectionString("Production")
#endif
        ?? $"Server={builder.Configuration.GetValue<string>("DB_HOST")};Database={builder.Configuration.GetValue<string>("DB_NAME", "ticky")};Uid={builder.Configuration.GetValue<string>("DB_USERNAME", "ticky")};Pwd={builder.Configuration.GetValue<string>("DB_PASSWORD")};";
    options.UseMySql(
        connectionString,
        ServerVersion.Create(
            new Version("8.0.36"),
            Microting.EntityFrameworkCore.MySql.Infrastructure.ServerType.MySql
        )
    );
#if DEBUG
    options.EnableSensitiveDataLogging();
#endif
});

builder
    .Services.AddIdentity<User, IdentityRole<int>>(options =>
    {
        options.Password.RequiredLength = 6;
        options.Password.RequireDigit = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.SignIn.RequireConfirmedEmail = false;
        // Wrong passwords at sign-in count against the account: after 5 in a row it is locked for 15 minutes.
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddEntityFrameworkStores<DataContext>()
    .AddSignInManager<SignUpAwareSignInManager>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = Constants.Cookies.Authentication;
    options.ExpireTimeSpan = TimeSpan.FromDays(365);
    options.SlidingExpiration = true;
    options.LoginPath = "/auth/login";
    // A page the user may not open (the admin panel) looks like one that doesn't exist, as boards they can't open do.
    options.AccessDeniedPath = "/not-found";

    // Secure whenever the request is HTTPS. Behind a TLS-terminating proxy that relies on the forwarded headers
    // (ASPNETCORE_FORWARDEDHEADERS_ENABLED, on in the Docker image); plain-HTTP setups keep working without Secure.
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

builder.Services.Configure<AntiforgeryOptions>(options =>
{
    options.Cookie.Name = Constants.Cookies.Antiforgery;
    options.HeaderName = Constants.Headers.Antiforgery;
});

builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
{
    options.TokenLifespan = TimeSpan.FromDays(7);
});

builder.Services.AddSignalR();

Constants.FULLY_OFFLINE = builder.Configuration.GetValue("FULLY_OFFLINE", true);
Constants.DISABLE_USER_SIGNUPS = builder.Configuration.GetValue("DISABLE_USER_SIGNUPS", false);
Constants.SMTP_ENABLED = builder.Configuration.GetValue("SMTP_ENABLED", false);
Constants.BASE_URL = builder
    .Configuration.GetValue("BASE_URL", "http://localhost:4088")
    .TrimEnd('/');
Constants.API_RATE_LIMIT = builder.Configuration.GetValue("API_RATE_LIMIT", Constants.Api.DEFAULT_RATE_LIMIT);

var mailKitOptions = builder.Configuration.GetSection("Email").Get<MailKitOptions>();

if (Constants.SMTP_ENABLED)
{
    if (mailKitOptions is null)
    {
        mailKitOptions = new MailKitOptions
        {
            Server = builder.Configuration.GetValue<string>("SMTP_HOST"),
            Port = builder.Configuration.GetValue<int>("SMTP_PORT"),
            SenderName = builder.Configuration.GetValue<string>("SMTP_DISPLAY_NAME"),
            SenderEmail = builder.Configuration.GetValue<string>("SMTP_EMAIL"),
            Password = builder.Configuration.GetValue<string>("SMTP_PASSWORD"),
            Account = builder.Configuration.GetValue<string>("SMTP_USERNAME"),
            Security = builder.Configuration.GetValue("SMTP_SECURITY", true)
        };
    }

    if (
        mailKitOptions is null
        || mailKitOptions.Server is null
        || mailKitOptions.SenderEmail is null
        || mailKitOptions.Password is null
        || mailKitOptions.Port == 0
        || mailKitOptions.SenderName is null
        || mailKitOptions.Account is null
    )
    {
        throw new InvalidOperationException(
            $"Some parts of the SMTP configuration are missing. Please add the necessary environment variables. Check the repository for more information: {Constants.REPOSITORY_URL}."
        );
    }
}

builder.Services.AddScoped<CodeService>();
builder.Services.AddScoped<CardService>();
builder.Services.AddScoped<AttachmentService>();
builder.Services.AddScoped<BoardService>();
builder.Services.AddScoped<ColumnService>();
builder.Services.AddScoped<LabelService>();
builder.Services.AddScoped<MembershipService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<ApiTokenService>();
builder.Services.AddDevityMailing<EmailService>(mailKitOptions!);
builder.Services.AddScoped<AvatarService>();
builder.Services.AddScoped<UserAccountService>();
builder.Services.AddScoped<CardNumberingService>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<TrelloImportService>();
builder.Services.AddScoped<ProjectExportService>();
builder.Services.AddScoped<ProjectImportService>();
builder.Services.AddSingleton<InformationService>();
builder.Services.AddSingleton<SignUpRateLimiter>();
builder.Services.AddSingleton<IBoardChangeNotifier, HubBoardChangeNotifier>();
builder.Services.AddHostedService<CleanupHostedService>();
builder.Services.AddHostedService<SnoozeHostedService>();
builder.Services.AddHostedService<RepeatHostedService>();

if (Constants.SMTP_ENABLED)
    builder.Services.AddHostedService<ReminderHostedService>();

builder
    .Services.AddDataProtection()
    .SetApplicationName("ticky-application")
    .PersistKeysToDbContext<DataContext>()
    .UseCryptographicAlgorithms(
        new AuthenticatedEncryptorConfiguration
        {
            EncryptionAlgorithm = EncryptionAlgorithm.AES_256_CBC,
            ValidationAlgorithm = ValidationAlgorithm.HMACSHA256
        }
    );

builder.Services.AddHttpClient();
builder.Services.AddHttpContextAccessor();

// Register the bearer scheme alongside Identity's cookie. AddIdentity already set the cookie
// as default; this just adds an extra scheme that API controllers opt into via policy.
builder
    .Services.AddAuthentication()
    .AddScheme<ApiTokenAuthenticationOptions, ApiTokenAuthenticationHandler>(
        Constants.Api.TokenScheme,
        _ => { }
    )
    .AddOidc(builder.Configuration);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(
        Constants.Policies.RequireAdmin,
        policy => policy.RequireClaim(ClaimTypes.Role, Constants.Roles.Admin).Build()
    );

    // Accepts either the signed-in browser user or a presented API token.
    options.AddPolicy(
        Constants.Policies.ApiCallerAuthenticated,
        policy => policy
            .AddAuthenticationSchemes(Constants.Api.TokenScheme, IdentityConstants.ApplicationScheme)
            .RequireAuthenticatedUser()
    );

    // For endpoints that change data: the browser user, or a token with the read and write scope.
    // Only token callers carry the scope claim.
    options.AddPolicy(
        Constants.Policies.ApiCallerCanWrite,
        policy => policy
            .AddAuthenticationSchemes(Constants.Api.TokenScheme, IdentityConstants.ApplicationScheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context =>
                !context.User.HasClaim(c => c.Type == Constants.Api.ScopeClaim)
                || context.User.HasClaim(Constants.Api.ScopeClaim, nameof(ApiTokenScope.ReadWrite))
            )
    );

    // A read and write token, never the cookie: a multipart body is a request another site can make the browser send
    // without a CORS preflight. The web UI uploads through AttachmentsController, which checks an antiforgery token.
    options.AddPolicy(
        Constants.Policies.ApiTokenCanWrite,
        policy => policy
            .AddAuthenticationSchemes(Constants.Api.TokenScheme)
            .RequireAuthenticatedUser()
            .RequireClaim(Constants.Api.ScopeClaim, nameof(ApiTokenScope.ReadWrite))
    );
});

// Enums are names ("High") both ways, a stable contract for API callers. Numbers are rejected, so a request
// can't store a value that isn't defined (e.g. "priority": 99). The HTTP JSON options get the same converter
// because the OpenAPI document is built from them, so it lists the names too.
static void UseApiJson(System.Text.Json.JsonSerializerOptions options) =>
    options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false));

builder.Services
    .AddControllers(options => options.Conventions.Add(new Ticky.Web.Controllers.Api.DefaultSuccessResponseConvention()))
    .AddJsonOptions(options =>
    {
        UseApiJson(options.JsonSerializerOptions);

        // Times are server-local both ways. Only here: in the HTTP JSON options, the OpenAPI document would no longer
        // know that times are strings.
        options.JsonSerializerOptions.Converters.Add(new ServerTimeJsonConverter());
    });
builder.Services.ConfigureHttpJsonOptions(options => UseApiJson(options.SerializerOptions));

// Every API error is a ProblemDetails body (RFC 9457), including the 401 and 403 from the auth middleware.
builder.Services.AddProblemDetails();
builder.Services.AddApiRateLimiting();

builder.Services.AddOpenApi(
    Constants.Api.DocumentName,
    options =>
    {
        options.ShouldInclude = description =>
            description.RelativePath?.StartsWith(Constants.Api.RoutePrefix + "/", StringComparison.OrdinalIgnoreCase) == true;
        options.AddDocumentTransformer<ApiDocumentTransformer>();

        // Stable, readable operation names (e.g. Cards_Create) for code generators and agents' tool lists. Query
        // parameters bound from a class (like BoardCardsQuery) come with their C# names; they're listed in camelCase
        // like every other name in the API. Binding ignores case, so both spellings work.
        options.AddOperationTransformer((operation, context, _) =>
        {
            if (context.Description.ActionDescriptor is Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor action)
                operation.OperationId ??= $"{action.ControllerName}_{action.ActionName}";

            foreach (var parameter in operation.Parameters?.OfType<Microsoft.OpenApi.OpenApiParameter>() ?? [])
            {
                if (parameter.In == Microsoft.OpenApi.ParameterLocation.Query && parameter.Name is { } name)
                    parameter.Name = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(name);
            }

            return Task.CompletedTask;
        });
    }
);

#if !DEBUG
// NOTE: In production, the application is expected to run behind a reverse proxy (e.g., Nginx, Traefik) that terminates HTTPS.
//       Binding to HTTP here is intentional and safe in that context. Do NOT expose this endpoint directly to the internet.
builder.WebHost.UseUrls("http://0.0.0.0:8080");
#endif

var app = builder.Build();

// Before anything else, so an upgrade that left the uploads behind, or a folder the app can't write to, stops here
// with what to do, rather than showing missing pictures and files.
if (UploadsFolderCheck.FindProblem(Constants.SAVE_UPLOADED_PATH, Constants.LEGACY_SAVE_UPLOADED_PATH) is { } uploadsProblem)
{
    app.Logger.LogCritical("{Problem}", uploadsProblem);
    return 1;
}

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<DataContext>()!;

    if (dbContext.Database.IsRelational())
        dbContext.Database.Migrate();

    DataSeeder.Seed(scope.ServiceProvider).GetAwaiter().GetResult();
    DataMigrator.Seed(scope.ServiceProvider).GetAwaiter().GetResult();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

// Show the not-found page for unknown page URLs. Only page visits (which ask for HTML) get it;
// images, scripts and API calls keep a plain 404, so they don't render the whole app.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.Use(
    (context, next) =>
    {
        var acceptsHtml = context.Request.Headers.Accept.Any(value =>
            value?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true
        );

        if (!acceptsHtml || context.Request.Path.StartsWithSegments("/api"))
            context.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;

        return next(context);
    }
);

// Public API errors without a body (the 401 and 403 from the auth middleware, unknown routes) get a
// ProblemDetails body like every other API error.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments(Constants.Api.BasePath),
    api =>
    {
        api.UseStatusCodePages();

        // An unexpected error is a plain 500 problem, not the app's error page. Development keeps the detailed one.
        if (!app.Environment.IsDevelopment())
            api.UseExceptionHandler();
    }
);

app.UseAntiforgery();

// Uploads are kept outside the web root (see Constants.SAVE_UPLOADED_PATH). Only avatars, in its images folder, are
// served as static files, under /uploaded/images: card attachments in its files folder are served by
// AttachmentsController, which forces a download or only previews images.
var avatarsPath = Path.GetFullPath(Constants.SAVE_UPLOADED_IMAGES_PATH);
Directory.CreateDirectory(avatarsPath);

// Nothing else under /uploaded may be served: not avatars of any type other than the allowed images (an .html or .svg
// avatar would run as a page on this domain), and nothing from a wwwroot/uploaded folder left from before 2.0, which
// MapStaticAssets would serve in development.
app.Use(
    (context, next) =>
    {
        var path = context.Request.Path;
        var isAllowedAvatar =
            path.StartsWithSegments(Constants.Mappings.UPLOADED_IMAGES_PATH)
            && Constants.Avatars.CONTENT_TYPES.ContainsKey(Path.GetExtension(path.Value ?? string.Empty));

        if (path.StartsWithSegments(Constants.Mappings.UPLOADED_PATH) && !isAllowedAvatar)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        // Set here rather than in UseStaticFiles: in development the static assets endpoint serves these instead.
        if (isAllowedAvatar)
            context.Response.Headers.XContentTypeOptions = "nosniff";

        return next(context);
    }
);

app.UseStaticFiles(
    new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(avatarsPath),
        RequestPath = Constants.Mappings.UPLOADED_IMAGES_PATH,
        ContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider(
            new Dictionary<string, string>(Constants.Avatars.CONTENT_TYPES, StringComparer.OrdinalIgnoreCase)
        ),
    }
);

app.UseAuthentication();
app.UseAuthorization();
// After authorization, which signs in API callers by their token or cookie, so limits are counted per user.
app.UseRateLimiter();

app.MapControllers();

// The API description generated from the controllers, and a page to browse and try it. Both are public: they
// describe the API, not anyone's data.
app.MapOpenApi(Constants.Api.OpenApiRoute);
app.MapScalarApiReference(
    Constants.Api.DocsPath,
    options =>
        options
            .WithTitle("Ticky API")
            .WithOpenApiRoutePattern(Constants.Api.OpenApiRoute)
            .AddDocument(Constants.Api.DocumentName)
            .AddPreferredSecuritySchemes(Constants.Api.SecuritySchemeName)
            // Ticky is self-hosted and can run fully offline, so nothing on the page may call Scalar's servers:
            // its script is served from the package, and its fonts, telemetry, AI chat and cloud tools are off.
            .DisableDefaultFonts()
            .DisableTelemetry()
            .DisableAgent()
            .DisableMcp()
            .HideDeveloperTools()
);

// A short guide to the API for AI agents, as Markdown: public like the API reference, since it describes the API and
// holds nothing of anyone's. The OpenAPI description points agents to it.
app.MapAgentGuide();

// Serves build-time assets fingerprinted and pre-compressed, with long-lived caching.
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapRazorPages();
app.MapHub<UpdateHub>(Constants.Hubs.UPDATE_HUB);

app.Run();

return 0;
