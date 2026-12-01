using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TurniejePro.Tests;

/// <summary>
/// Kryterium akceptacji epiku PayPal: „<c>Secret</c> nie występuje w repozytorium” (KAN-309). Sprawdza budowę repozytorium,
/// a nie konkretne wartości: w plikach konfiguracji nie ma <c>PayPal:Secret</c> ani <c>PayPal:ClientId</c>, żaden
/// plik tekstowy nie przypisuje im prawdziwej wartości (poprawne są tylko wzorce w rodzaju „&lt;secret&gt;”, bo takie
/// są w dokumentacji), nie ma plików z lokalnymi sekretami, a projekt API korzysta z User Secrets. Test celowo nie
/// zna żadnych prawdziwych danych, więc sam ich nie ujawnia. W raporcie podaje plik, linię i nazwę klucza, nigdy wartość.
/// </summary>
public sealed partial class PayPalSecretsNotInRepositoryTests
{
    private static readonly Lazy<RepositoryFiles> Repository = new(RepositoryFiles.Find);

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".json", ".md", ".yml", ".yaml", ".props", ".targets", ".csproj", ".slnx", ".http", ".razor", ".cshtml",
        ".txt", ".config", ".xml", ".html", ".js", ".ps1", ".sh", ".runsettings", ".editorconfig", ".gitignore", ".gitattributes", ".env"
    };

    // --- Repozytorium ---

    [Fact]
    public void Repository_IsFound_AndThereIsSomethingToCheck()
    {
        var files = Repository.Value.Paths;

        Assert.Contains("TurniejePro.slnx", files);
        Assert.True(files.Count(path => IsAppSettings(path)) >= 2, "Nie znaleziono plików appsettings*.json: strażnik niczego by nie sprawdził.");
        Assert.True(files.Count(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) > 50, "Za mało plików źródłowych: strażnik szukałby w złym miejscu.");
    }

    [Fact]
    public void AppSettings_HaveNoPayPalCredentials_AndDefaultToFakeMode()
    {
        var problems = new List<string>();

        foreach (var path in Repository.Value.Paths.Where(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(
                    Repository.Value.ReadAllText(path),
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException) when (!IsAppSettings(path))
            {
                continue; // inne pliki .json (np. mapy źródeł) nie są konfiguracją
            }

            using (document)
            {
                problems.AddRange(FindJsonCredentials(document.RootElement).Select(key => $"{path}: {key}"));
                problems.AddRange(FindNonFakeMode(document.RootElement).Select(mode => $"{path}: PayPal:Mode={mode} (w repozytorium ma być Fake)"));
            }
        }

        Assert.True(problems.Count == 0, "Konfiguracja w repozytorium nie może zawierać danych PayPala ani trybu innego niż Fake:\n" + string.Join('\n', problems));
    }

    [Fact]
    public void NoTextFile_AssignsValueToPayPalCredentials()
    {
        var problems = new List<string>();

        foreach (var path in Repository.Value.Paths.Where(IsTextFile))
        {
            foreach (var (line, key) in FindCredentialAssignments(Repository.Value.ReadAllText(path)))
            {
                problems.Add($"{path}:{line} (PayPal:{key})");
            }
        }

        Assert.True(
            problems.Count == 0,
            "Dane dostępowe PayPala trzymamy w User Secrets, nie w plikach repozytorium (docs/payments.md). Wartości nie są pokazywane. Znaleziono:\n" + string.Join('\n', problems));
    }

    [Fact]
    public void NoFileWithLocalSecretsIsInTheRepository()
    {
        var local = Repository.Value.Paths.Where(path => IsLocalSecretsFile(Path.GetFileName(path))).ToList();

        Assert.True(local.Count == 0, "Pliki z lokalnymi sekretami nie należą do repozytorium:\n" + string.Join('\n', local));
    }

    [Fact]
    public void ApiProject_KeepsItsSecretsInUserSecrets()
    {
        var project = Repository.Value.Paths.Single(path => path.EndsWith("TurniejePro.Api.csproj", StringComparison.OrdinalIgnoreCase));

        Assert.Matches("<UserSecretsId>[^<]+</UserSecretsId>", Repository.Value.ReadAllText(project));
    }

    [Fact]
    public void Gitignore_ExcludesLocalSecretFiles()
    {
        var gitignore = Repository.Value.ReadAllText(".gitignore");

        foreach (var pattern in new[] { "secrets.json", ".env", "appsettings.Local.json" })
        {
            Assert.Contains(pattern, gitignore, StringComparison.Ordinal);
        }
    }

    // --- Czy wykrywanie działa (na wymyślonych tekstach, składanych tak, by ten plik sam się nie oflagował) ---

    [Theory]
    [InlineData("user-secrets set", "Secret", "abc123", true)]
    [InlineData("user-secrets set", "ClientId", "abc123", true)]
    [InlineData("user-secrets set", "Secret", "<secret>", false)]
    [InlineData("env", "Secret", "abc123", true)]
    [InlineData("env", "Secret", "${{ secrets.PAYPAL_SECRET }}", false)]
    [InlineData("yaml", "ClientId", "abc123", true)]
    [InlineData("json", "Secret", "abc123", true)]
    public void Detector_FlagsRealValues_AndAllowsPlaceholders(string style, string key, string value, bool shouldFlag)
    {
        var name = Name(key);
        var text = style switch
        {
            "user-secrets set" => $"dotnet user-secrets set \"{name}\" \"{value}\" --project src/Api",
            "env" => $"{name.Replace(":", "__", StringComparison.Ordinal)}={value}",
            "yaml" => $"{name}: {value}",
            _ => $"\"{name}\": \"{value}\""
        };

        var findings = FindCredentialAssignments(text);

        Assert.Equal(shouldFlag, findings.Count > 0);
    }

    [Theory]
    [InlineData("Sprawdź {0}:ClientId i {0}:Secret w User Secrets.")]
    [InlineData("| `{0}:Secret` | tylko User Secrets |")]
    [InlineData("dotnet user-secrets set \"{0}:Mode\" \"Sandbox\"")]
    public void Detector_IgnoresProse_AndOtherSettings(string template)
    {
        Assert.Empty(FindCredentialAssignments(string.Format(System.Globalization.CultureInfo.InvariantCulture, template, "PayPal")));
    }

    [Theory]
    [InlineData("""{"PayPal":{"Secret":"abc123"}}""", true)]
    [InlineData("""{"PayPal":{"ClientId":"abc123","Mode":"Fake"}}""", true)]
    [InlineData("""{"Outer":{"PayPal":{"Secret":"abc123"}}}""", true)]
    [InlineData("""{"PayPal":{"Secret":"","ClientId":null,"Mode":"Fake"}}""", false)]
    [InlineData("""{"PayPal":{"Secret":"<secret>"}}""", false)]
    [InlineData("""{"Jwt":{"Secret":"abc123"}}""", false)]
    public void JsonDetector_FlagsCredentialsOnlyInPayPalSection(string json, bool shouldFlag)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Equal(shouldFlag, FindJsonCredentials(document.RootElement).Count > 0);
    }

    [Theory]
    [InlineData(":")]
    [InlineData("__")]
    public void JsonDetector_FlagsFlatKeys(string separator)
    {
        using var document = JsonDocument.Parse($"{{\"{string.Concat("PayPal", separator, "Secret")}\":\"abc123\"}}");

        Assert.Single(FindJsonCredentials(document.RootElement));
    }

    [Theory]
    [InlineData("""{"PayPal":{"Mode":"Sandbox"}}""", true)]
    [InlineData("""{"PayPal":{"Mode":"Fake"}}""", false)]
    [InlineData("""{"PayPal":{"Currency":"PLN"}}""", false)]
    public void ModeDetector_FlagsAnythingButFake(string json, bool shouldFlag)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Equal(shouldFlag, FindNonFakeMode(document.RootElement).Count > 0);
    }

    // --- Wykrywanie ---

    /// <summary>Nazwa klucza w konfiguracji; składana, żeby w tym pliku nie stał ciąg, którego szuka strażnik.</summary>
    private static string Name(string key) => string.Concat("PayPal", ":", key);

    private static bool IsAppSettings(string path) =>
        Path.GetFileName(path).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
        && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool IsTextFile(string path) =>
        TextExtensions.Contains(Path.GetExtension(path))
        && !path.Contains("/wwwroot/lib/", StringComparison.Ordinal)
        && !path.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalSecretsFile(string fileName) =>
        fileName.Equals("secrets.json", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals(".env", StringComparison.OrdinalIgnoreCase)
        || (fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) && !fileName.Equals(".env.example", StringComparison.OrdinalIgnoreCase))
        || (fileName.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".local.json", StringComparison.OrdinalIgnoreCase));

    /// <summary>Wzorce zamiast prawdziwych wartości (np. „&lt;secret&gt;” w dokumentacji, odwołania do sekretów CI).</summary>
    private static bool IsPlaceholder(string value) =>
        value.StartsWith('<') || value.StartsWith('$') || value.StartsWith('%') || value.StartsWith("{{", StringComparison.Ordinal)
        || value.StartsWith("...", StringComparison.Ordinal) || value.StartsWith('…');

    /// <summary>Linie, w których dane PayPala dostają wartość: polecenie user-secrets, zmienna środowiskowa, YAML/INI.</summary>
    private static List<(int Line, string Key)> FindCredentialAssignments(string text)
    {
        var findings = new List<(int Line, string Key)>();
        var lines = text.Split('\n');

        for (var index = 0; index < lines.Length; index++)
        {
            foreach (var regex in new[] { UserSecretsCommand(), CredentialAssignment() })
            {
                findings.AddRange(
                    regex.Matches(lines[index])
                        .Where(match => !IsPlaceholder(match.Groups["value"].Value))
                        .Select(match => (index + 1, match.Groups["key"].Value)));
            }
        }

        return findings;
    }

    /// <summary>Klucze <c>Secret</c> i <c>ClientId</c> z niepustą, prawdziwą wartością w sekcji PayPal dowolnego obiektu JSON.</summary>
    private static List<string> FindJsonCredentials(JsonElement element)
    {
        var findings = new List<string>();
        CollectCredentials(element, insidePayPal: false, findings);

        return findings;
    }

    private static void CollectCredentials(JsonElement element, bool insidePayPal, List<string> findings)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectCredentials(item, insidePayPal, findings);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var flatKey = property.Name.Replace("__", ":", StringComparison.Ordinal);
            var isFlat = flatKey.StartsWith("PayPal:", StringComparison.OrdinalIgnoreCase);
            var key = isFlat ? flatKey["PayPal:".Length..] : property.Name;

            if ((insidePayPal || isFlat) && IsCredentialKey(key) && HasRealValue(property.Value))
            {
                findings.Add($"PayPal:{key}");
            }

            CollectCredentials(property.Value, property.Name.Equals("PayPal", StringComparison.OrdinalIgnoreCase), findings);
        }
    }

    private static bool IsCredentialKey(string key) =>
        key.Equals("Secret", StringComparison.OrdinalIgnoreCase) || key.Equals("ClientId", StringComparison.OrdinalIgnoreCase);

    private static bool HasRealValue(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) && !IsPlaceholder(value.GetString()!);

    private static List<string> FindNonFakeMode(JsonElement element)
    {
        var findings = new List<string>();
        CollectModes(element, findings);

        return findings;
    }

    private static void CollectModes(JsonElement element, List<string> findings)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectModes(item, findings);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals("PayPal", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object
                && property.Value.TryGetProperty("Mode", out var mode)
                && !string.Equals(mode.GetString(), "Fake", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(mode.ToString());
            }

            CollectModes(property.Value, findings);
        }
    }

    [GeneratedRegex("""user-secrets\s+set\s+["']?PayPal:(?<key>Secret|ClientId)["']?\s+["']?(?<value>[^"'\s]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UserSecretsCommand();

    [GeneratedRegex("""PayPal(?::|__)(?<key>Secret|ClientId)["']?\s*[:=]\s*["']?(?<value>[^"'\s,}]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialAssignment();

    /// <summary>
    /// Pliki repozytorium: te, które są w Git albo w katalogu roboczym i nie są ignorowane (czyli trafiłyby do commita).
    /// Gdy Git jest niedostępny, przegląda katalog roboczy bez katalogów budowania.
    /// </summary>
    private sealed class RepositoryFiles
    {
        private static readonly string[] SkippedDirectories = [".git", "bin", "obj", "node_modules", "TestResults", ".vs", "coverage-report"];

        private RepositoryFiles(string root, List<string> paths)
        {
            Root = root;
            Paths = paths;
        }

        public string Root { get; }

        /// <summary>Ścieżki względem katalogu głównego, z ukośnikami.</summary>
        public List<string> Paths { get; }

        public static RepositoryFiles Find()
        {
            var root = FindRoot()
                ?? throw new InvalidOperationException(
                    "Nie znaleziono katalogu głównego repozytorium (szukano pliku TurniejePro.slnx nad katalogiem testów). Strażnik sekretów nie ma czego sprawdzać.");

            return new RepositoryFiles(root, ListWithGit(root) ?? Walk(root));
        }

        public string ReadAllText(string relativePath) => File.ReadAllText(System.IO.Path.Combine(Root, relativePath));

        private static string? FindRoot()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(System.IO.Path.Combine(directory.FullName, "TurniejePro.slnx")))
                {
                    return directory.FullName;
                }
            }

            return null;
        }

        private static List<string>? ListWithGit(string root)
        {
            try
            {
                var info = new ProcessStartInfo("git")
                {
                    WorkingDirectory = root,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    StandardOutputEncoding = Encoding.UTF8
                };
                foreach (var argument in new[] { "ls-files", "--cached", "--others", "--exclude-standard", "-z" })
                {
                    info.ArgumentList.Add(argument);
                }

                using var process = Process.Start(info);
                if (process is null)
                {
                    return null;
                }

                var error = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
                {
                    process.Kill();

                    return null;
                }

                error.Wait();

                return process.ExitCode == 0
                    ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(path => File.Exists(System.IO.Path.Combine(root, path))).ToList()
                    : null;
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return null; // brak Gita: przeglądamy katalog roboczy
            }
        }

        private static List<string> Walk(string root)
        {
            var paths = new List<string>();
            var pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var subdirectory in Directory.EnumerateDirectories(directory))
                {
                    if (!SkippedDirectories.Contains(System.IO.Path.GetFileName(subdirectory), StringComparer.OrdinalIgnoreCase))
                    {
                        pending.Push(subdirectory);
                    }
                }

                paths.AddRange(Directory.EnumerateFiles(directory)
                    .Select(file => System.IO.Path.GetRelativePath(root, file).Replace('\\', '/')));
            }

            return paths;
        }
    }
}
