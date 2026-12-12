namespace Ticky.Base
{
    public static class Constants
    {
        public static bool SMTP_ENABLED = true;
        public static bool FULLY_OFFLINE;
        public static bool DISABLE_USER_SIGNUPS = false;
        public static string BASE_URL = string.Empty;
        public const string REPOSITORY_URL = "https://github.com/dkorecko/Ticky";

        /// <summary>How many API requests one user may make a minute, across all their tokens; 0 for no limit.</summary>
        public static int API_RATE_LIMIT = Api.DEFAULT_RATE_LIMIT;
#if DEBUG
        public const string APP_NAME = "Ticky [DEV]";
#else
        public const string APP_NAME = "Ticky";
#endif

        /// <summary>Signing in through an OpenID Connect provider, set from the <c>OIDC_*</c> environment variables.</summary>
        public static class Oidc
        {
            /// <summary>The authentication scheme, also stored as the provider of every linked login.</summary>
            public const string SCHEME = "oidc";

            /// <summary>Whether a provider is configured.</summary>
            public static bool ENABLED;

            /// <summary>The provider's address, for messages about it.</summary>
            public static string AUTHORITY = string.Empty;

            /// <summary>What the provider is called on the sign-in button and in the settings.</summary>
            public static string DISPLAY_NAME = "single sign-on";

            /// <summary>Whether someone the provider vouches for gets an account when none is linked to them yet.</summary>
            public static bool CREATE_ACCOUNTS = true;

            /// <summary>Whether the sign-in page tucks the password form away behind a link.</summary>
            public static bool HIDE_PASSWORD_SIGN_IN;
        }

        public static class CascadingParameters
        {
            public const string CurrentAccount = "CurrentAccount";
            public const string MainLayout = "MainLayout";
        }

        public static class Codes
        {
            /// <summary>How long a code mailed to confirm an e-mail address or reset a password can be used for.</summary>
            public const int LIFETIME_IN_MINUTES = 30;

            /// <summary>How soon after a code was created another one can be requested for the same account.</summary>
            public const int RESEND_DELAY_IN_SECONDS = 60;

            /// <summary>How many guesses a code allows. The code is deleted by the last wrong one.</summary>
            public const int MAX_ATTEMPTS = 5;

            /// <summary>What the code inputs accept: 8 letters or digits, the dash in the middle is optional.</summary>
            public const string INPUT_PATTERN = @"\s*[A-Za-z0-9]{4}-?[A-Za-z0-9]{4}\s*";

            /// <summary>Placeholder shown in the code inputs.</summary>
            public const string EXAMPLE = "K7M2-QX4P";

            /// <summary>
            /// The one answer for every code that is refused, so it doesn't tell a wrong e-mail address from a wrong,
            /// expired or used up code.
            /// </summary>
            public const string REJECTED_MESSAGE =
                "The e-mail address or the code was not correct, or the code has expired.";
        }

        public static class Cookies
        {
            public const string Authentication = "ticky-auth";
            public const string Antiforgery = "ticky-antiforgery";
        }

        public static class Headers
        {
            /// <summary>
            /// Carries the antiforgery token on requests the browser makes with fetch (the attachment upload).
            /// </summary>
            public const string Antiforgery = "X-Ticky-Antiforgery";
        }

        public static class Defaults
        {
            public const string ADMIN_EMAIL = "admin@ticky.com";
            public const string ADMIN_PASSWORD = "abc123";
        }

        public static class Emails
        {
            public static readonly string BASE_PATH = Path.Combine(WWW_ROOT, "emails");

            public static class Mappings
            {
                public const string VERIFICATION_CODE = "{VERIFICATION_CODE}";
                public const string CODE_LIFETIME_IN_MINUTES = "{CODE_LIFETIME_IN_MINUTES}";
                public const string CODE_MAX_ATTEMPTS = "{CODE_MAX_ATTEMPTS}";
                public const string CARD_CODE = "{CARD_CODE}";
                public const string CARD_TEXT = "{CARD_TEXT}";
                public const string CARD_SCHEDULED_FOR = "{CARD_SCHEDULED_FOR}";
                public const string CARD_DESCRIPTION = "{CARD_DESCRIPTION}";
                public const string CARD_SUBTASKS = "{CARD_SUBTASKS}";
                public const string CARD_URL = "{CARD_URL}";
                public const string BASE_URL = "{BASE_URL}";
                public const string CARD_DEADLINE = "{CARD_DEADLINE}";
                public const string CARD_DEADLINE_SECTION = "{CARD_DEADLINE_SECTION}";
                public const string CARD_DESCRIPTION_SECTION = "{CARD_DESCRIPTION_SECTION}";
                public const string CARD_SUBTASKS_SECTION = "{CARD_SUBTASKS_SECTION}";
                public const string SUBTASK_TEXT = "{SUBTASK_TEXT}";
                public const string SUBTASK_ICON = "{SUBTASK_ICON}";
                public const string SUBTASK_ICON_COLOR = "{SUBTASK_ICON_COLOR}";
                public const string SUBTASK_COMPLETED_CLASS = "{SUBTASK_COMPLETED_CLASS}";
            }
        }

        public static class Hubs
        {
            public const string UPDATE_HUB = "/updatehub";
        }

        public static class Limits
        {
            public const int MINIMUM_SECOND_HOSTED_SERVICE_DELAY = 15;
            public const int DEFAULT_NOTIFICATION_TIME_IN_MS = 5000;
            public const int FILE_NAME_LENGTH = 10;
            public const long MAX_FILE_SIZE = 15360 * 1024;
            public const long MAX_IMAGE_SIZE = MAX_FILE_SIZE;
            public const long MAX_JSON_SIZE = MAX_FILE_SIZE;
            public const int MAX_FILES = 20;

            /// <summary>A request uploading one file: the file plus room for the multipart framing around it.</summary>
            public const long MAX_UPLOAD_REQUEST_SIZE = MAX_FILE_SIZE + 64 * 1024;
            public const int DEBOUNCE_TIME_IN_MS = 1000;
            public const int MAX_DISPLAY_NAME_LENGTH = 64;

            /// <summary>The most days a board may wait before archiving done cards (<see cref="Entities.Board.ArchiveDoneCardsAfterDays"/>).</summary>
            public const int MAX_ARCHIVE_AFTER_DAYS = 3650;

            /// <summary>Identity stores e-mails and user names in columns of this length.</summary>
            public const int MAX_EMAIL_LENGTH = 256;

            public const int MIN_USER_NAME_LENGTH = 3;
            public const int MAX_USER_NAME_LENGTH = 32;
        }

        /// <summary>Project exports: templates and full backups, and importing them again.</summary>
        public static class ProjectExport
        {
            /// <summary>The <c>format</c> every export starts with, so other JSON files are told apart.</summary>
            public const string FORMAT = "ticky-project";

            /// <summary>The version of the format this Ticky writes, and the newest it can read.</summary>
            public const int VERSION = 1;

            /// <summary>Where a full backup's archive keeps the project, next to the attachments' files.</summary>
            public const string MANIFEST_ENTRY = "project.json";

            /// <summary>The folder in a full backup's archive that holds the attachments' files.</summary>
            public const string ATTACHMENTS_FOLDER = "attachments/";

            /// <summary>
            /// How far a backup's attachments may unpack, as a multiple of the archive's size, so a small upload can't
            /// fill the disk. Ticky packs them uncompressed; an archive packed again by hand stays well below this.
            /// </summary>
            public const int MAX_UNPACK_RATIO = 20;

            /// <summary>How far any archive's attachments may unpack, whatever its size.</summary>
            public const long MIN_UNPACKED_LIMIT = 100L * 1024 * 1024;

            /// <summary>
            /// The largest list of files an archive may have. It's held in memory too; this is enough for about 200,000
            /// attachments.
            /// </summary>
            public const long MAX_FILE_LIST_SIZE = 16L * 1024 * 1024;

            /// <summary>The most people a backup may mention. Importing shows its members.</summary>
            public const int MAX_PEOPLE = 10_000;

            /// <summary>The highest card number an import takes over, so the numbers after it can't overflow.</summary>
            public const int MAX_CARD_NUMBER = 1_000_000_000;

            /// <summary>
            /// The largest project description that is read, and so that is exported: a template, or a backup's
            /// <see cref="MANIFEST_ENTRY"/> unpacked. It's limited because it's held in memory; attachments aren't.
            /// </summary>
            public const long MAX_MANIFEST_SIZE = 128L * 1024 * 1024;
        }

        public static class Attachments
        {
            public const string AVIF_FILE_EXTENSION = ".avif";
            public const string AVIF_CONTENT_TYPE = "image/avif";

            public static readonly HashSet<string> IMAGE_FILE_EXTENSIONS =
            new(StringComparer.OrdinalIgnoreCase)
            {
                AVIF_FILE_EXTENSION,
                ".bmp",
                ".gif",
                ".jpeg",
                ".jpg",
                ".png",
                ".webp"
            };
        }

        public static class Avatars
        {
            /// <summary>
            /// The only image types accepted as profile pictures, with their content types. Avatars are served
            /// publicly as static files, so anything else (e.g. .html or .svg) is neither saved nor served.
            /// </summary>
            public static readonly Dictionary<string, string> CONTENT_TYPES =
            new(StringComparer.OrdinalIgnoreCase)
            {
                { ".png", "image/png" },
                { ".jpg", "image/jpeg" },
                { ".jpeg", "image/jpeg" },
                { ".gif", "image/gif" },
                { ".webp", "image/webp" },
                { Attachments.AVIF_FILE_EXTENSION, Attachments.AVIF_CONTENT_TYPE }
            };
        }

        public static class Mappings
        {
            public const string LOGIN_PATH = "/auth/login";
            public const string LOGOUT_PATH = "/auth/logout";
            public const string CREDENTIALS_PATH = "/settings/3";
            public const string BOARD_PATH = "/boards";
            public const string ATTACHMENTS_API_PATH = "/api/attachments";
            public const string ATTACHMENTS_DOWNLOAD_PATH = ATTACHMENTS_API_PATH + "/download";
            public const string ATTACHMENTS_PREVIEW_PATH = ATTACHMENTS_API_PATH + "/preview";
            public const string UPLOADED_PATH = "/uploaded";
            public const string UPLOADED_IMAGES_PATH = UPLOADED_PATH + "/images";
        }

        public static class Policies
        {
            public const string RequireAdmin = "RequireAdmin";

            /// <summary>Accepts either the Identity cookie or a bearer API token. API controllers use this.</summary>
            public const string ApiCallerAuthenticated = "ApiCallerAuthenticated";

            /// <summary>
            /// Like <see cref="ApiCallerAuthenticated"/>, but API tokens also need the read and write scope.
            /// Endpoints that change data use this.
            /// </summary>
            public const string ApiCallerCanWrite = "ApiCallerCanWrite";

            /// <summary>
            /// Only read and write API tokens, not the browser's sign-in. For endpoints that take bodies a page on
            /// another site could send along with the cookie without asking first (multipart file uploads).
            /// </summary>
            public const string ApiTokenCanWrite = "ApiTokenCanWrite";
        }

        public static class Roles
        {
            public const string Admin = "Admin";
        }

        public static class Api
        {
            /// <summary>Authentication scheme name for bearer API tokens (stacked alongside Identity's cookie).</summary>
            public const string TokenScheme = "ApiToken";

            /// <summary>Version of the public API: part of its routes, and the name and version of its OpenAPI document.</summary>
            public const string Version = "v1";

            /// <summary>
            /// Route prefix of the public API, for the controllers' route templates. The attachment and health
            /// endpoints under /api serve the app itself.
            /// </summary>
            public const string RoutePrefix = "api/" + Version;

            /// <summary>Request path of the public API, for matching requests.</summary>
            public const string BasePath = "/" + RoutePrefix;

            /// <summary>Name of the OpenAPI document describing this version, served at <see cref="OpenApiPath"/>.</summary>
            public const string DocumentName = Version;

            /// <summary>Route the OpenAPI documents are served from, shared by the document and the API reference.</summary>
            public const string OpenApiRoute = "/openapi/{documentName}.json";

            /// <summary>The OpenAPI document, <see cref="OpenApiRoute"/> filled in with <see cref="DocumentName"/>.</summary>
            public const string OpenApiPath = "/openapi/" + DocumentName + ".json";

            /// <summary>The browsable API reference.</summary>
            public const string DocsPath = "/api/docs";

            /// <summary>The short guide to the API for AI agents, as Markdown.</summary>
            public const string AgentGuidePath = "/api/agent-guide.md";

            /// <summary>Name of the bearer security scheme in the OpenAPI document.</summary>
            public const string SecuritySchemeName = "Bearer";

            /// <summary>Token plaintext prefix. Lets humans and server logs spot a Ticky API token at a glance.</summary>
            public const string TokenPrefix = "tky_";

            /// <summary>Random-bytes length behind the prefix. 32 bytes = 256 bits of entropy.</summary>
            public const int TokenRandomBytes = 32;

            public const int TokenNameMaxLength = 80;

            /// <summary>Claim carrying the <see cref="Enums.ApiTokenScope"/> of the token a request was made with.</summary>
            public const string ScopeClaim = "ticky:api_scope";

            /// <summary>How often a token's last-used time is written, so busy clients don't cause a write per request.</summary>
            public static readonly TimeSpan LastUsedPrecision = TimeSpan.FromMinutes(1);

            /// <summary>Requests a minute one user may make unless <c>API_RATE_LIMIT</c> says otherwise.</summary>
            public const int DEFAULT_RATE_LIMIT = 600;

            /// <summary>Name of the rate limiting policy the API's controllers use.</summary>
            public const string RateLimitPolicy = "api";

            /// <summary>
            /// Query parameter a token may come in on when connecting to the live-update hub, since browsers can't send
            /// headers with WebSocket connections. SignalR clients use it for their access token.
            /// </summary>
            public const string HubTokenParameter = "access_token";
        }

        /// <summary>
        /// The formats a card repeat's settings must have, shared by the repeat dialog and
        /// <see cref="Entities.Owned.RepeatInfo.Validate"/>. The patterns end in <c>\z</c>: <c>$</c> would also accept a
        /// trailing newline ("Sun\n"), a day no date ever matches.
        /// </summary>
        public static class Repeat
        {
            /// <summary>Days of the week to repeat on, like <c>Mon,Wed,Fri</c>.</summary>
            public const string WEEK_DAYS_PATTERN =
                @"^(Mon|Tue|Wed|Thu|Fri|Sat|Sun)(?:,(Mon|Tue|Wed|Thu|Fri|Sat|Sun))*\z";

            /// <summary>Days of the month to repeat on, like <c>1,15,31</c>.</summary>
            public const string MONTH_DAYS_PATTERN = @"^(3[01]|[12][0-9]|[1-9])(?:,(3[01]|[12][0-9]|[1-9]))*\z";

            /// <summary>The largest interval for the "every x days/weeks/months/years" repeats.</summary>
            public const int MAX_INTERVAL = 999;

            /// <summary>How far ahead a repeat may start, so the next date always fits in a <see cref="DateTime"/>.</summary>
            public const int MAX_YEARS_AHEAD = 100;
        }

        public static class StorageKeys
        {
            public const string BoardPreferences = "Ticky_BoardPreferences";
            public const string FilterPreferencesPrefix = "Ticky_FilterPreferences";
        }

        public static readonly string WWW_ROOT = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,
            "wwwroot"
        );
        public static readonly string INFORMATION_PATH = Path.Combine(WWW_ROOT, "information.json");
        /// <summary>
        /// Where uploaded files are kept, relative to the working directory: <c>/app/data/uploads</c> in the Docker image.
        /// Outside the web root, so nothing in it is ever served as a static file by accident.
        /// </summary>
        public static readonly string SAVE_UPLOADED_PATH = "data/uploads";

        /// <summary>Where uploaded files were kept before Ticky 2.0, inside the web root.</summary>
        public static readonly string LEGACY_SAVE_UPLOADED_PATH = "wwwroot/uploaded";
        public static readonly string SAVE_UPLOADED_IMAGES_PATH = $"{SAVE_UPLOADED_PATH}/images";
        public static readonly string SAVE_UPLOADED_FILES_PATH = $"{SAVE_UPLOADED_PATH}/files";
        public static readonly string ACCESS_UPLOADED_PATH = $".{Mappings.UPLOADED_PATH}";
        public static readonly string ACCESS_UPLOADED_IMAGES_PATH = $".{Mappings.UPLOADED_IMAGES_PATH}";

        public const string REPEATED_KEY = "is repeated by";

        public static readonly Dictionary<string, string> LINK_TYPE_PAIRS =
            new()
            {
                { "is blocked by", "blocks" },
                { "is tested by", "tests" },
                { "relates to", "relates to" },
                { REPEATED_KEY, "repeats" }
            };
    }
}
