using SomethingNeedDoing.Core.Events;
using SomethingNeedDoing.Core.Interfaces;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace SomethingNeedDoing.Managers;

/// <summary>
/// Manages Git macros, including downloading, updating, and version control.
/// </summary>
public class GitMacroManager : IDisposable
{
    private readonly IMacroScheduler _scheduler;
    private readonly MetadataParser _metadataParser;
    private readonly HttpClient _httpClient = new()
    {
        DefaultRequestHeaders =
        {
            { "User-Agent", "SomethingNeedDoing/1.0" }
        }
    };
    private readonly TimeSpan _updateCooldown = TimeSpan.FromMinutes(5);
    private volatile bool _disposed;

    /// <summary>
    /// Event raised when a macro is updated.
    /// </summary>
    public event EventHandler<GitMacroUpdateEventArgs>? MacroUpdated;

    /// <summary>
    /// Event raised when a macro update fails.
    /// </summary>
    public event EventHandler<GitMacroUpdateEventArgs>? MacroUpdateFailed;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitMacroManager"/> class.
    /// </summary>
    /// <param name="scheduler">The macro scheduler.</param>
    /// <param name="gitService">The git service.</param>
    /// <param name="metadataParser">The metadata parser.</param>
    public GitMacroManager(IMacroScheduler scheduler, IGitService gitService, MetadataParser metadataParser)
    {
        _scheduler = scheduler;
        _metadataParser = metadataParser;
        _ = UpdateAllMacros();

        // TODO: This is like this because having a parametered construct meant that IMacroDependencies couldn't be deserialized by the json deserializer
        foreach (var macro in C.Macros)
            foreach (var dependency in macro.Metadata.Dependencies)
                if (dependency is GitDependency gitDependency)
                    gitDependency.SetGitService(gitService);
    }

    /// <summary>
    /// Initializes all Git macros by loading them from config and checking for updates.
    /// </summary>
    /// <remarks>只有這個載入批次看「自動更新」勾選；匯入、通知鈴的手動更新、版本歷史還原都不受它限制。</remarks>
    public async Task UpdateAllMacros()
    {
        await CheckForUpdates();
        foreach (var m in C.Macros.Where(m => m.GitInfo.HasUpdate && !m.GitInfo.AutoUpdate))
            FrameworkLogger.Info($"Auto Update is off for {m.Name}; update left for a manual update");
        await Task.WhenAll([.. C.Macros.Where(m => m.GitInfo.HasUpdate && m.GitInfo.AutoUpdate).Select(m => UpdateMacro(m, null))]);
    }

    /// <summary>
    /// Adds a new Git macro from a full GitHub URL.
    /// </summary>
    /// <param name="githubUrl">The full GitHub URL (e.g., https://github.com/owner/repo/blob/branch/path)</param>
    /// <returns>The created Git macro.</returns>
    public async Task<ConfigMacro> AddGitMacroFromUrl(string githubUrl)
    {
        var (repositoryUrl, filePath, branch) = ParseGitHubUrl(githubUrl);
        if (string.IsNullOrEmpty(repositoryUrl) || string.IsNullOrEmpty(filePath))
            throw new ArgumentException("Invalid GitHub URL. Please use format: https://github.com/owner/repo/blob/branch/path");

        // Store the full GitHub URL in RepositoryUrl for UI consistency
        var macro = new ConfigMacro
        {
            GitInfo =
            {
                RepositoryUrl = githubUrl, // Store the full URL
                FilePath = filePath,
                Branch = branch
            }
        };

        await UpdateMacro(macro);
        await Svc.Framework.RunOnFrameworkThread(() =>
        {
            C.Macros.Add(macro);
            C.Save();
        });

        return macro;
    }

    public async Task<ConfigMacro> AddGitInfoToMacro(ConfigMacro macro, string githubUrl)
    {
        var (repositoryUrl, filePath, branch) = ParseGitHubUrl(githubUrl);
        if (string.IsNullOrEmpty(repositoryUrl) || string.IsNullOrEmpty(filePath))
            throw new ArgumentException("Invalid GitHub URL. Please use format: https://github.com/owner/repo/blob/branch/path");

        macro.GitInfo = new GitInfo
        {
            RepositoryUrl = githubUrl, // Store the full URL
            FilePath = filePath,
            Branch = branch
        };

        await UpdateMacro(macro);
        await Svc.Framework.RunOnFrameworkThread(C.Save);
        return macro;
    }

    /// <summary>
    /// Adds a new Git macro.
    /// </summary>
    /// <param name="repositoryUrl">The Git repository URL.</param>
    /// <param name="filePath">The file path within the repository.</param>
    /// <param name="branch">The branch name.</param>
    /// <returns>The created Git macro.</returns>
    public async Task<ConfigMacro> AddGitMacro(string repositoryUrl, string filePath, string branch = "main")
    {
        var (owner, repo) = GetOwnerAndRepo(repositoryUrl);
        if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
            throw new ArgumentException("Invalid repository URL");

        var macro = new ConfigMacro
        {
            GitInfo =
            {
                RepositoryUrl = repositoryUrl,
                FilePath = filePath,
                Branch = branch,
                Owner = owner,
                Repo = repo
            }
        };

        await UpdateMacro(macro);
        await Svc.Framework.RunOnFrameworkThread(() =>
        {
            C.Macros.Add(macro);
            C.Save();
        });

        return macro;
    }

    /// <summary>
    /// Checks for updates to a macro.
    /// </summary>
    /// <param name="macro">The macro to check.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task CheckForUpdates(ConfigMacro macro)
    {
        if (!macro.IsGitMacro) return;
        if (DateTime.Now - macro.GitInfo.LastUpdateCheck < _updateCooldown)
        {
            FrameworkLogger.Info($"Skipping update check for {macro.Name} (last checked {macro.GitInfo.LastUpdateCheck})");
            return;
        }

        var (owner, repo) = GetOwnerAndRepo(macro.GitInfo.RepositoryUrl);
        if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
            return;

        // Remove .git suffix if present
        repo = repo.EndsWith(".git") ? repo[..^4] : repo;

        var filePath = macro.GitInfo.FilePath;
        FrameworkLogger.Debug($"Checking for updates for {macro.Name}");
        FrameworkLogger.Debug($"File: {filePath}");

        var url = CommitsUrl(owner, repo, macro.GitInfo) + "&per_page=1";
        FrameworkLogger.Debug($"Requesting: {url}");

        var response = await _httpClient.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            FrameworkLogger.Error($"Failed to check for updates: {response.StatusCode} - {error}");
            return;
        }

        var content = await response.Content.ReadAsStringAsync();
        var commits = JsonSerializer.Deserialize<List<JsonElement>>(content) ?? [];

        if (commits.Count > 0)
        {
            var latestCommit = commits[0].GetProperty("sha").GetString();
            if (latestCommit != macro.GitInfo.CommitHash)
            {
                macro.GitInfo.HasUpdate = true;
                FrameworkLogger.Info($"Update available for {macro.Name} ({macro.GitInfo.CommitHash} → {latestCommit})");
            }
            else
            {
                macro.GitInfo.HasUpdate = false;
                FrameworkLogger.Info($"No updates available for {macro.Name} ({macro.GitInfo.CommitHash} == {latestCommit})");
            }
        }

        macro.GitInfo.LastUpdateCheck = DateTime.Now;
    }

    /// <summary>
    /// Checks for updates to all macros.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task CheckForUpdates()
    {
        foreach (var macro in C.Macros.Where(m => m.IsGitMacro))
            await CheckForUpdates(macro);
    }

    public async Task UpdateMacro(ConfigMacro macro)
    {
        await CheckForUpdates(macro);
        if (macro.GitInfo.HasUpdate)
            await UpdateMacro(macro, null);
        macro.GitInfo.HasUpdate = false;
    }

    public class GitCommit
    {
        public string Hash { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public DateTime Date { get; set; }
        public string Url { get; set; } = string.Empty;
        public string HtmlUrl { get; set; } = string.Empty;
    }

    public async Task<List<GitCommit>> GetCommitHistory(ConfigMacro macro)
    {
        if (!macro.IsGitMacro)
            return [];

        var (owner, repo) = GetOwnerAndRepo(macro.GitInfo.RepositoryUrl);
        if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
        {
            FrameworkLogger.Error($"Invalid repository URL: {macro.GitInfo.RepositoryUrl}");
            return [];
        }

        FrameworkLogger.Debug($"Getting commit history for {macro.Name}");
        FrameworkLogger.Debug($"Repository URL: {macro.GitInfo.RepositoryUrl}");
        FrameworkLogger.Debug($"Extracted - Owner: {owner}, Repo: {repo}");

        // Remove .git suffix if present
        repo = repo.EndsWith(".git") ? repo[..^4] : repo;

        var filePath = macro.GitInfo.FilePath;
        FrameworkLogger.Debug($"File path: {filePath}");

        var url = CommitsUrl(owner, repo, macro.GitInfo);
        FrameworkLogger.Debug($"Requesting: {url}");

        var response = await _httpClient.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            FrameworkLogger.Error($"Failed to get commit history: {response.StatusCode} - {error}");
            FrameworkLogger.Error($"Request URL: {url}");
            FrameworkLogger.Error($"Repository URL: {macro.GitInfo.RepositoryUrl}");
            FrameworkLogger.Error($"Owner: {owner}, Repo: {repo}, File: {filePath}");
            throw new Exception($"Failed to get commit history: {response.StatusCode}");
        }

        var content = await response.Content.ReadAsStringAsync();
        var commits = JsonSerializer.Deserialize<List<JsonElement>>(content) ?? [];

        FrameworkLogger.Debug($"Found {commits.Count} commits for file {filePath}");

        return [.. commits.Select(c => new GitCommit
        {
            Hash = c.GetProperty("sha").GetString() ?? string.Empty,
            Message = c.GetProperty("commit").GetProperty("message").GetString() ?? string.Empty,
            // 提交者沒有對應的 GitHub 帳號時 author 是 null，退回提交裡寫的名字。
            Author = c.GetProperty("author") is { ValueKind: JsonValueKind.Object } account && account.TryGetProperty("login", out var login)
                ? login.GetString() ?? string.Empty
                : c.GetProperty("commit").GetProperty("author").GetProperty("name").GetString() ?? string.Empty,
            Date = c.GetProperty("commit").GetProperty("author").GetProperty("date").GetDateTime(),
            Url = c.GetProperty("url").GetString() ?? string.Empty,
            HtmlUrl = c.GetProperty("html_url").GetString() ?? string.Empty
        })];
    }

    /// <summary>
    /// Updates a macro to a specific commit.
    /// </summary>
    /// <param name="macro">The macro to update.</param>
    /// <param name="commitHash">The commit hash to update to.</param>
    /// <param name="isLatest">是不是最新版；不是的話換成功後關掉自動更新，不然下次載入又會被更新回最新。</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task UpdateToCommit(ConfigMacro macro, string commitHash, bool isLatest = false)
    {
        try
        {
            await UpdateMacro(macro, commitHash);
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, $"Failed to update macro {macro.Name} to commit {commitHash}");
        }

        // 相依更新失敗時內容也已經換掉，所以看版本有沒有真的換成，不看有沒有擲例外。
        if (isLatest || _disposed || !macro.GitInfo.AutoUpdate || macro.GitInfo.CommitHash != commitHash)
            return;
        await Svc.Framework.RunOnFrameworkThread(() =>
        {
            macro.GitInfo.AutoUpdate = false;
            C.Save();
            Svc.Chat.PrintMessage($"巨集「{macro.Name}」已還原到舊版，自動更新已關閉，免得下次載入又換回最新版；要恢復請到巨集設定勾選「自動更新」。");
        });
    }

    // 不帶 sha 的話 GitHub 回的是預設分支的紀錄，和巨集設定的分支對不上。
    private static string CommitsUrl(string owner, string repo, GitInfo info)
        => $"https://api.github.com/repos/{owner}/{repo}/commits?sha={Uri.EscapeDataString(info.Branch)}&path={Uri.EscapeDataString(info.FilePath)}";

    /// <summary>
    /// Gets the owner and repository name from a repository URL.
    /// </summary>
    /// <param name="url">The repository URL (can be full GitHub URL or base repo URL).</param>
    /// <returns>The owner and repository name.</returns>
    private (string owner, string repo) GetOwnerAndRepo(string url)
    {
        if (string.IsNullOrEmpty(url))
            return (string.Empty, string.Empty);

        try
        {
            if (url.StartsWith("git://"))
            {
                // git://owner/repo/branch/path
                var parts = url.Substring(6).Split('/');
                if (parts.Length >= 2)
                    return (parts[0], parts[1]);
                return (string.Empty, string.Empty);
            }
            else
            {
                var uri = new Uri(url);
                var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

                if (segments.Length < 2)
                    return (string.Empty, string.Empty);

                // Always return the first two segments (owner/repo) regardless of URL type
                return (segments[0], segments[1]);
            }
        }
        catch (Exception ex)
        {
            FrameworkLogger.Error(ex, $"Failed to parse repository URL: {url}");
            return (string.Empty, string.Empty);
        }
    }

    /// <summary>
    /// Parses a full GitHub URL to extract repository URL, file path, and branch.
    /// </summary>
    /// <param name="url">The full GitHub URL (e.g., https://github.com/owner/repo/blob/branch/path)</param>
    /// <returns>The repository URL, file path, and branch.</returns>
    private (string repositoryUrl, string filePath, string branch) ParseGitHubUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (segments.Length < 5 || segments[2] != "blob")
                return (string.Empty, string.Empty, "main");

            var owner = segments[0];
            var repo = segments[1];
            var branch = segments[3];
            var filePath = string.Join("/", segments[4..]);
            filePath = Uri.UnescapeDataString(filePath);

            var repositoryUrl = $"https://github.com/{owner}/{repo}";
            return (repositoryUrl, filePath, branch);
        }
        catch
        {
            return (string.Empty, string.Empty, "main");
        }
    }

    /// <summary>
    /// Updates a macro.
    /// </summary>
    /// <param name="macro">The macro to update.</param>
    /// <param name="specificCommit">The specific commit to update to.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task UpdateMacro(ConfigMacro macro, string? specificCommit = null)
    {
        if (!macro.IsGitMacro)
            return;

        var (owner, repo) = GetOwnerAndRepo(macro.GitInfo.RepositoryUrl);
        if (string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(repo))
            return;

        repo = repo.EndsWith(".git") ? repo[..^4] : repo;

        var filePath = macro.GitInfo.FilePath;
        FrameworkLogger.Debug($"Updating macro {macro.Name}");
        FrameworkLogger.Debug($"File: {filePath}");

        string commitHash;
        if (specificCommit != null)
            commitHash = specificCommit;
        else
        {
            var url = CommitsUrl(owner, repo, macro.GitInfo) + "&per_page=1";
            FrameworkLogger.Debug($"Requesting: {url}");

            var response = await _httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                FrameworkLogger.Error($"Failed to get latest commit: {response.StatusCode} - {error}");
                throw new Exception($"Failed to get latest commit: {response.StatusCode}");
            }

            var content = await response.Content.ReadAsStringAsync();
            var commits = JsonSerializer.Deserialize<List<JsonElement>>(content) ?? [];
            if (commits.Count == 0)
            {
                FrameworkLogger.Error("No commits found for file");
                throw new Exception("No commits found for file");
            }

            commitHash = commits[0].GetProperty("sha").GetString() ?? throw new Exception("Failed to get commit hash");
        }

        // Download the file content
        var fileUrl = $"https://raw.githubusercontent.com/{owner}/{repo}/{commitHash}/{filePath}";
        FrameworkLogger.Debug($"Downloading file from: {fileUrl}");

        var fileResponse = await _httpClient.GetAsync(fileUrl);
        if (!fileResponse.IsSuccessStatusCode)
        {
            var error = await fileResponse.Content.ReadAsStringAsync();
            FrameworkLogger.Error($"Failed to download file: {fileResponse.StatusCode} - {error} from url [{fileUrl}] for macro [{macro.Name}]");
            throw new Exception($"Failed to download file: {fileResponse.StatusCode}");
        }

        var fileContent = await fileResponse.Content.ReadAsStringAsync();

        if (_disposed || !await Svc.Framework.RunOnFrameworkThread(() => ApplyDownloadedContent(macro, fileContent, commitHash)))
            return;

        try
        {
            await UpdateDependencies(macro);
        }
        finally
        {
            // 相依更新失敗時內容也已經換掉了：照樣存檔並刷新編輯器，免得舊緩衝區被存回去。
            if (!_disposed)
            {
                await Svc.Framework.RunOnFrameworkThread(() =>
                {
                    if (_disposed) return;
                    C.Save();
                    MacroUpdated?.Invoke(this, new GitMacroUpdateEventArgs(macro));
                });
            }
        }
        FrameworkLogger.Info($"Successfully updated macro {macro.Name} to commit {commitHash}");
    }

    /// <summary>
    /// 在框架執行緒上換掉巨集內容與中繼資料。觸發器、觸發器的介面設定與 <c>plugins_to_disable</c> 沿用使用者現有的，
    /// 遠端要求的只記進 <c>Requested*</c> 等使用者在設定頁確認；觸發器集合不變，所以不必重新訂閱。
    /// </summary>
    private bool ApplyDownloadedContent(ConfigMacro macro, string fileContent, string commitHash)
    {
        if (_disposed)
            return false;

        _scheduler.StopMacro(macro.Id);

        var previous = macro.Metadata;
        var parsed = _metadataParser.ParseMetadata(fileContent, previous);
        MetadataParser.KeepUserTriggers(parsed, previous);
        parsed.PluginsToDisable = [.. previous.PluginsToDisable];

        macro.Content = fileContent;
        macro.GitInfo.CommitHash = commitHash;
        macro.GitInfo.HasUpdate = false;
        macro.GitInfo.LastUpdateCheck = DateTime.Now;
        macro.Metadata = parsed;

        var pending = parsed.RequestedTriggerEvents.Where(t => !parsed.TriggerEvents.Contains(t)).ToList();
        if (pending.Count > 0)
            FrameworkLogger.Info($"Macro {macro.Name} asks for triggers [{string.Join(", ", pending)}]; not applied until confirmed in its settings");
        return true;
    }

    /// <summary>
    /// Updates the dependencies of a macro.
    /// </summary>
    /// <param name="macro">The macro to update dependencies for.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    private async Task UpdateDependencies(ConfigMacro macro)
    {
        foreach (var dependency in macro.Metadata.Dependencies)
        {
            if (dependency.Type == DependencyType.Remote && dependency.Source.StartsWith("git://"))
            {
                var depMacro = new ConfigMacro();
                var parts = dependency.Source[6..].Split('/');
                if (parts.Length >= 4)
                {
                    var owner = parts[0];
                    var repo = parts[1];
                    var branch = parts[2];
                    var filePath = string.Join("/", parts.Skip(3));
                    depMacro.GitInfo = new GitInfo
                    {
                        RepositoryUrl = $"https://github.com/{owner}/{repo}",
                        FilePath = filePath,
                        Branch = branch
                    };
                }
                else
                {
                    depMacro.GitInfo = new GitInfo
                    {
                        RepositoryUrl = dependency.Source[6..],
                        FilePath = dependency.Name,
                        Branch = "main"
                    };
                }
                await UpdateMacro(depMacro);
            }
            else
            {
                // For non-Git dependencies, just ensure they're available
                if (!await dependency.IsAvailableAsync())
                    throw new InvalidOperationException($"Dependency {dependency.Name} is not available");
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        _httpClient.Dispose();
    }
}
