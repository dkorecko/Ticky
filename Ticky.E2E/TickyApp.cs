using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MySqlConnector;

namespace Ticky.E2E;

/// <summary>The real app, running against a database of its own that is dropped again afterwards.</summary>
public sealed class TickyApp : IAsyncDisposable
{
    /// <summary>
    /// The MySQL server to create the database on, e.g. <c>Server=127.0.0.1;Uid=root;Pwd=...</c>. The tests are skipped
    /// without it.
    /// </summary>
    private const string MYSQL_VARIABLE = "TICKY_E2E_MYSQL";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    private readonly string _server;
    private readonly string _database = $"ticky_e2e_{Guid.NewGuid():N}";
    private readonly DirectoryInfo _workingDirectory = Directory.CreateTempSubdirectory("ticky-e2e-");
    private readonly StringBuilder _output = new();
    private Process? _process;

    public int Port { get; } = FreePort();

    /// <summary>What the app logged so far.</summary>
    public string Output
    {
        get
        {
            lock (_output)
                return _output.ToString();
        }
    }

    private TickyApp(string server) => _server = server;

    /// <param name="firstRun">
    /// Leaves the admin as a new instance has them: with the default credentials, which have to be changed on the first
    /// sign-in.
    /// </param>
    /// <param name="settings">Environment variables to start it with, on top of the usual ones.</param>
    public static async Task<TickyApp> StartAsync(bool firstRun = false, IReadOnlyDictionary<string, string>? settings = null)
    {
        var server = Environment.GetEnvironmentVariable(MYSQL_VARIABLE);

        if (string.IsNullOrEmpty(server))
            Assert.Ignore($"Set {MYSQL_VARIABLE} to run the end-to-end tests (see CONTRIBUTING.md).");

#if !DEBUG
        Assert.Ignore("Only the Debug build can be started on any port.");
#endif

        var app = new TickyApp(server!);

        try
        {
            await app.RunAsync(firstRun, settings ?? new Dictionary<string, string>());
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task RunAsync(bool firstRun, IReadOnlyDictionary<string, string> settings)
    {
        await ExecuteAsync($"CREATE DATABASE `{_database}`");

        var project = Path.Combine(RepositoryRoot(), "Ticky.Web");
        // The same configuration and framework as these tests are built for.
        var output = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var assembly = Path.Combine(project, "bin", output.Parent!.Name, output.Name, "Ticky.Web.dll");

        var start = new ProcessStartInfo("dotnet", [assembly])
        {
            // Uploads are saved relative to it.
            WorkingDirectory = _workingDirectory.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_CONTENTROOT"] = project;
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{Port}";
        // Takes precedence over the developer's own database in the user secrets.
        start.Environment["ConnectionStrings__Development"] = new MySqlConnectionStringBuilder(_server) { Database = _database }.ConnectionString;
        start.Environment["SMTP_ENABLED"] = "false";
        start.Environment["FULLY_OFFLINE"] = "true";
        start.Environment["API_RATE_LIMIT"] = "100000";

        // No provider, and the usual behaviour once a test adds one, whatever the developer's own environment or user
        // secrets say.
        foreach (var name in start.Environment.Keys.Where(x => x.StartsWith("OIDC_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);

        start.Environment["OIDC_AUTHORITY"] = string.Empty;
        start.Environment["OIDC_CLIENT_ID"] = string.Empty;
        start.Environment["OIDC_CLIENT_SECRET"] = string.Empty;
        start.Environment["OIDC_DISPLAY_NAME"] = "single sign-on";
        start.Environment["OIDC_SCOPES"] = "openid profile email";
        start.Environment["OIDC_CREATE_ACCOUNTS"] = "true";
        start.Environment["OIDC_HIDE_PASSWORD_SIGN_IN"] = "false";

        foreach (var (name, value) in settings)
            start.Environment[name] = value;

        _process = Process.Start(start)!;
        _process.OutputDataReceived += (_, args) => Log(args.Data);
        _process.ErrorDataReceived += (_, args) => Log(args.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        await WaitUntilRunningAsync();

        // Otherwise the only user there is has to choose a new password first.
        if (!firstRun)
            await SkipNewCredentialsAsync();
    }

    /// <summary>Lets every user there is sign in without choosing new credentials first.</summary>
    public Task SkipNewCredentialsAsync() =>
        ExecuteAsync($"UPDATE `{_database}`.`AspNetUsers` SET `NeedsNewCredentials` = FALSE");

    /// <summary>Keeps every change to a card from being saved until it's disposed of. Cards can still be loaded.</summary>
    public async Task<IAsyncDisposable> HoldBackCardChangesAsync()
    {
        // Not pooled, so that closing the connection ends the transaction.
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(_server) { Database = _database, Pooling = false }.ConnectionString);

        try
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand("BEGIN; SELECT COUNT(*) FROM `Cards` FOR UPDATE", connection);
            await command.ExecuteScalarAsync();

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task WaitUntilRunningAsync()
    {
        using var client = new HttpClient();
        var waiting = Stopwatch.StartNew();

        while (waiting.Elapsed < StartTimeout && !_process!.HasExited)
        {
            try
            {
                using var response = await client.GetAsync($"http://127.0.0.1:{Port}/auth/login");

                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException) { }

            await Task.Delay(200);
        }

        throw new InvalidOperationException($"Ticky didn't start.\n{Output}");
    }

    private void Log(string? line)
    {
        if (line is null)
            return;

        lock (_output)
            _output.AppendLine(line);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new MySqlConnection(_server);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Ticky.sln")))
                return directory.FullName;

        throw new InvalidOperationException("The tests have to run from within the repository.");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not null)
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);

            await _process.WaitForExitAsync();
            _process.Dispose();
        }

        await ExecuteAsync($"DROP DATABASE IF EXISTS `{_database}`");
        _workingDirectory.Delete(recursive: true);
    }
}
