using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;

namespace TurniejePro.E2E;

/// <summary>
/// Uruchamia w izolacji procesy API i Blazor na wolnych portach z tymczasową bazą SQLite
/// oraz przeglądarkę Chromium w Playwright na czas testów E2E (KAN-317).
/// </summary>
public sealed class TurniejeProAppFixture : IAsyncLifetime
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"TurniejePro.E2E.{Guid.NewGuid():N}");
    private readonly StringBuilder _apiOutput = new();
    private readonly StringBuilder _blazorOutput = new();
    private Process? _apiProcess;
    private Process? _blazorProcess;
    private IPlaywright? _playwright;

    public string ApiBaseUrl { get; private set; } = string.Empty;

    public string BlazorBaseUrl { get; private set; } = string.Empty;

    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDirectory);
        var dbPath = Path.Combine(_tempDirectory, "e2e.db");
        var repoRoot = FindRepositoryRoot();
        var configuration = GetBuildConfiguration();

        var apiPort = GetFreeTcpPort();
        var blazorPort = GetFreeTcpPort();
        ApiBaseUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{apiPort}");
        BlazorBaseUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{blazorPort}");

        _apiProcess = StartDotnetProject(
            repoRoot,
            "src/TurniejePro.API/TurniejePro.Api.csproj",
            configuration,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Development",
                ["ASPNETCORE_URLS"] = ApiBaseUrl,
                ["ConnectionStrings__DefaultConnection"] = $"Data Source={dbPath}",
                ["Jwt__Key"] = "E2E_Test_Secret_Key_Must_Be_At_Least_32_Characters_Long!",
                ["Jwt__Issuer"] = "TurniejePro",
                ["Jwt__Audience"] = "TurniejePro",
                ["PayPal__Mode"] = "Fake",
                ["DevSeed__SeedDemoData"] = "false",
                ["DevSeed__OrganizerPassword"] = string.Empty
            },
            _apiOutput);

        await WaitUntilReadyAsync($"{ApiBaseUrl}/api/v1/health", _apiProcess, "TurniejePro.API", _apiOutput);

        _blazorProcess = StartDotnetProject(
            repoRoot,
            "src/TurniejePro.Blazor/TurniejePro.Blazor.csproj",
            configuration,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Development",
                ["ASPNETCORE_URLS"] = BlazorBaseUrl,
                ["Api__BaseUrl"] = $"{ApiBaseUrl}/"
            },
            _blazorOutput);

        await WaitUntilReadyAsync($"{BlazorBaseUrl}/", _blazorProcess, "TurniejePro.Blazor", _blazorOutput);

        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.CloseAsync();
        }

        _playwright?.Dispose();

        StopProcess(_blazorProcess);
        StopProcess(_apiProcess);

        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Katalog tymczasowy może być jeszcze krótko zablokowany przez kończący się proces.
        }
    }

    private static Process StartDotnetProject(
        string repoRoot,
        string projectRelativePath,
        string configuration,
        IReadOnlyDictionary<string, string?> environmentOverrides,
        StringBuilder outputBuffer)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add(configuration);
        startInfo.ArgumentList.Add("--no-launch-profile");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(projectRelativePath);

        foreach (var (key, value) in environmentOverrides)
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => AppendLine(outputBuffer, e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(outputBuffer, e.Data);

        if (!process.Start())
        {
            throw new InvalidOperationException($"Nie udało się uruchomić projektu {projectRelativePath}.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task WaitUntilReadyAsync(
        string healthUrl,
        Process process,
        string serviceName,
        StringBuilder outputBuffer)
    {
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"Proces {serviceName} zakończył się przedwcześnie kodem {process.ExitCode}.\n{GetOutput(outputBuffer)}");
            }

            try
            {
                using var response = await httpClient.GetAsync(healthUrl);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Serwer jeszcze nasłuchuje / startuje.
            }
            catch (TaskCanceledException)
            {
                // Timeout pojedynczej próby podczas startu.
            }

            await Task.Delay(250);
        }

        throw new TimeoutException(
            $"Usługa {serviceName} nie odpowiedziała pod adresem {healthUrl} w ciągu 45 s.\n{GetOutput(outputBuffer)}");
    }

    private static void StopProcess(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
            // Proces mógł się już zakończyć.
        }
        finally
        {
            process.Dispose();
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TurniejePro.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Nie znaleziono pliku TurniejePro.slnx w katalogach nadrzędnych.");
    }

    private static string GetBuildConfiguration()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static void AppendLine(StringBuilder buffer, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (buffer)
        {
            buffer.AppendLine(line);
        }
    }

    private static string GetOutput(StringBuilder buffer)
    {
        lock (buffer)
        {
            return buffer.ToString();
        }
    }
}
