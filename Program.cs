using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Resources;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Playwright;

record ServerSpec(int Code, string Name);

record EtaRankingEntry(
    [property: JsonPropertyName("CharacterCode")] int CharacterCode,
    [property: JsonPropertyName("Rank")] int Rank,
    [property: JsonPropertyName("UserId")] string UserId,
    [property: JsonPropertyName("Level")] int Level,
    [property: JsonPropertyName("Essence")] long Essence
);

record EtaRankingDocument(
    [property: JsonPropertyName("CollectDate")] string CollectDate,
    [property: JsonPropertyName("LastUpdate")] string LastUpdate,
    [property: JsonPropertyName("Servers")] Dictionary<string, List<EtaRankingEntry>> Servers
);

record PageExtract(
    string LastUpdate,
    bool IsEmpty,
    bool ChallengeDetected,
    int BodyLength,
    string Title,
    List<EtaRankingEntry> Rows
);

record CrawlerSettings
{
    [JsonPropertyName("OutputBaseDir")]
    public string OutputBaseDir { get; init; } = string.Empty;
}

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    private const string DefaultArchiveRawBaseUrl = "https://raw.githubusercontent.com/Bad-Factory/TalesWeaver_Eta_Ranking_Archive/main";

    private static readonly ServerSpec[] Servers =
    [
        new(7, "하이아칸"),
        new(16, "네냐플")
    ];

    private static readonly Dictionary<int, string> CharacterNames = new()
    {
        [0] = "루시안",
        [1] = "보리스",
        [2] = "막시민",
        [3] = "시벨린",
        [4] = "조슈아",
        [5] = "란지에",
        [6] = "이자크",
        [7] = "밀라",
        [8] = "티치엘",
        [9] = "이스핀",
        [10] = "나야트레이",
        [11] = "아나이스",
        [12] = "클로에",
        [13] = "벤야",
        [14] = "이솔렛",
        [15] = "로아미니",
        [16] = "녹턴",
        [17] = "리체",
        [18] = "예프넨"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EtaRankingCrawler",
        "settings.json");

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly SemaphoreSlim PlaywrightInstallLock = new(1, 1);

    private readonly TextBox _txtOutputDir = new()
    {
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 2, 6, 0)
    };
    private readonly Button _btnBrowse = new() { Text = "찾아보기", Width = 84, Height = 26, Margin = new Padding(0) };

    private readonly Label _lblStatus = new() { AutoSize = true, Text = "대기 중" };
    private readonly Label _lblCount = new() { AutoSize = true, Text = "누적: 0건" };
    private readonly ProgressBar _progress = new()
    {
        Dock = DockStyle.Fill,
        Height = 18,
        Minimum = 0,
        Maximum = Servers.Length,
        Margin = new Padding(0, 3, 0, 3)
    };
    private readonly Button _btnStart = new() { Text = "작업 실행", Width = 104, Height = 30, Margin = new Padding(0, 0, 6, 0) };
    private readonly Button _btnStop = new() { Text = "작업 중지", Width = 104, Height = 30, Enabled = false, Margin = new Padding(0) };
    private readonly TextBox _txtLog = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font("Consolas", 8.5f)
    };

    private readonly string _archiveRawBaseUrl = DefaultArchiveRawBaseUrl.TrimEnd('/');

    private CancellationTokenSource? _cts;
    private IBrowserContext? _activeContext;
    private IBrowser? _activeBrowser;
    private bool _shouldExitAfterFinish;
    private bool _autoStartOnShown;
    private bool _autoStartTriggered;

    public MainForm()
    {
        TryApplyAppIcon();

        Text = "Eta Ranking 크롤러";
        ClientSize = new Size(507, 360);
        MinimumSize = new Size(373, 227);
        StartPosition = FormStartPosition.CenterScreen;
        FormClosing += (_, _) =>
        {
            SaveSettings(showLog: false);
            RequestStop();
        };

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(10, 8, 10, 10)
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var dirLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 4)
        };
        dirLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        dirLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        dirLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lblDir = new Label
        {
            Text = "TWChatOverlay 폴더",
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.None,
            Padding = new Padding(0, 5, 6, 0)
        };

        dirLayout.Controls.Add(lblDir, 0, 0);
        dirLayout.Controls.Add(_txtOutputDir, 1, 0);
        dirLayout.Controls.Add(_btnBrowse, 2, 0);

        var statusPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 2, 0, 2)
        };
        statusPanel.Controls.Add(_lblStatus);
        statusPanel.Controls.Add(new Label { Text = "  |  ", AutoSize = true, Margin = new Padding(0) });
        statusPanel.Controls.Add(_lblCount);

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 3, 0, 6)
        };
        buttonPanel.Controls.Add(_btnStart);
        buttonPanel.Controls.Add(_btnStop);

        rootLayout.Controls.Add(dirLayout, 0, 0);
        rootLayout.Controls.Add(statusPanel, 0, 1);
        rootLayout.Controls.Add(_progress, 0, 2);
        rootLayout.Controls.Add(buttonPanel, 0, 3);
        rootLayout.Controls.Add(_txtLog, 0, 4);

        Controls.Add(rootLayout);

        var loadedSettings = LoadSettings(out var detectedFromParent);
        _txtOutputDir.Text = loadedSettings.OutputBaseDir;

        _autoStartOnShown = detectedFromParent;
        if (detectedFromParent)
        {
            SaveSettings(showLog: false);
            AppendLog($"상위 폴더에서 TWChatOverlay.exe를 감지해 경로를 자동 설정했습니다: {_txtOutputDir.Text}");
            AppendLog("자동 실행 모드로 작업을 시작합니다.");
        }

        Shown += async (_, _) =>
        {
            if (!_autoStartOnShown || _autoStartTriggered) return;
            _autoStartTriggered = true;
            await StartAsync();
        };

        _btnBrowse.Click += (_, _) => BrowseOutputDir();
        _txtOutputDir.Leave += (_, _) => SaveSettings(showLog: false);

        _btnStart.Click += async (_, _) => await StartAsync();
        _btnStop.Click += (_, _) => RequestStop();
    }

    private void TryApplyAppIcon()
    {
        try
        {
            var associated = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (associated != null)
            {
                Icon = associated;
                return;
            }
        }
        catch
        {
        }

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(".resources", StringComparison.OrdinalIgnoreCase));
            if (resName != null)
            {
                var baseName = resName[..^".resources".Length];
                var rm = new ResourceManager(baseName, asm);
                if (rm.GetObject("favicon") is Icon resIcon)
                {
                    Icon = resIcon;
                }
            }
        }
        catch
        {
        }
    }

    private static bool TryGetParentOverlayDir(out string parentDir)
    {
        parentDir = string.Empty;
        try
        {
            var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var parent = Directory.GetParent(baseDir);
            if (parent is null) return false;

            var candidateExe = Path.Combine(parent.FullName, "TWChatOverlay.exe");
            if (!File.Exists(candidateExe)) return false;

            parentDir = parent.FullName.TrimEnd('\\', '/');
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static CrawlerSettings LoadSettings(out bool detectedFromParent)
    {
        CrawlerSettings? saved = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                saved = JsonSerializer.Deserialize<CrawlerSettings>(json);
            }
        }
        catch
        {
        }

        if (TryGetParentOverlayDir(out var parentDir))
        {
            detectedFromParent = true;
            return new CrawlerSettings { OutputBaseDir = parentDir };
        }

        detectedFromParent = false;
        var fallbackDir = !string.IsNullOrWhiteSpace(saved?.OutputBaseDir)
            ? saved.OutputBaseDir.Trim()
            : AppContext.BaseDirectory.TrimEnd('\\', '/');

        return new CrawlerSettings { OutputBaseDir = fallbackDir };
    }

    private void SaveSettings(bool showLog)
    {
        var baseDir = GetNormalizedBaseDir();
        if (_txtOutputDir.Text != baseDir)
        {
            _txtOutputDir.Text = baseDir;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var settings = new CrawlerSettings { OutputBaseDir = baseDir };
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsPath, json, new UTF8Encoding(false));
            if (showLog)
            {
                AppendLog($"TWChatOverlay 폴더 저장 완료: {baseDir}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[설정 저장 오류] {ex.Message}");
        }
    }

    private void BrowseOutputDir()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "TWChatOverlay 폴더를 선택하세요 (하위 Cache\\remote에 저장됨)",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(GetNormalizedBaseDir())
                ? GetNormalizedBaseDir()
                : AppContext.BaseDirectory
        };

        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _txtOutputDir.Text = dialog.SelectedPath;
            SaveSettings(showLog: true);
        }
    }

    private string GetNormalizedBaseDir()
    {
        var raw = _txtOutputDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return AppContext.BaseDirectory.TrimEnd('\\', '/');
        }
        return raw.TrimEnd('\\', '/');
    }

    private static string GetRemoteOutputPath(string baseDir)
    {
        return Path.Combine(baseDir, "Cache", "remote", "EtaRankingService.json");
    }

    private void StopRunningOverlayProcesses(string targetExePath)
    {
        int currentPid = Environment.ProcessId;
        var fullTarget = Path.GetFullPath(targetExePath);
        Process[] candidates;

        try
        {
            candidates = Process.GetProcessesByName("TWChatOverlay");
        }
        catch (Exception ex)
        {
            AppendLog($"[오버레이 프로세스 조회 오류] {ex.Message}");
            return;
        }

        foreach (var proc in candidates)
        {
            using (proc)
            {
                if (proc.Id == currentPid) continue;

                try
                {
                    string? procPath = null;
                    try { procPath = proc.MainModule?.FileName; } catch { }

                    if (!string.IsNullOrWhiteSpace(procPath) &&
                        !string.Equals(Path.GetFullPath(procPath), fullTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (proc.CloseMainWindow() && proc.WaitForExit(3000))
                    {
                        AppendLog($"실행 중인 TWChatOverlay.exe 종료 완료 (PID: {proc.Id})");
                        continue;
                    }

                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                    AppendLog($"실행 중인 TWChatOverlay.exe 강제 종료 완료 (PID: {proc.Id})");
                }
                catch (Exception ex)
                {
                    AppendLog($"[오버레이 종료 오류] PID {proc.Id}: {ex.Message}");
                }
            }
        }
    }

    private void LaunchOverlayAndExit(string baseDir)
    {
        var exePath = Path.Combine(baseDir, "TWChatOverlay.exe");
        if (File.Exists(exePath))
        {
            StopRunningOverlayProcesses(exePath);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = baseDir,
                    UseShellExecute = true
                });
                AppendLog($"TWChatOverlay.exe 실행 완료: {exePath}");
            }
            catch (Exception ex)
            {
                AppendLog($"[오버레이 실행 오류] {ex.Message}");
            }
        }
        else
        {
            AppendLog($"TWChatOverlay.exe가 없어 실행을 건너뜁니다: {exePath}");
        }

        _shouldExitAfterFinish = true;
    }

    private async Task SyncRemoteIfNewerAsync(string outPath, CancellationToken token)
    {
        try
        {
            string localLastUpdate = await ReadLocalLastUpdateAsync(outPath);
            string? remoteLastUpdate = null;

            using var idxRes = await SharedHttpClient.GetAsync($"{_archiveRawBaseUrl}/index.json", token);
            if (idxRes.IsSuccessStatusCode)
            {
                var idxJson = await idxRes.Content.ReadAsStringAsync(token);
                using var doc = JsonDocument.Parse(idxJson);
                if (doc.RootElement.TryGetProperty("lastUpdate", out var prop))
                {
                    remoteLastUpdate = prop.GetString();
                }

                if (!IsRemoteNewer(remoteLastUpdate, localLastUpdate))
                {
                    return;
                }

                using var latestRes = await SharedHttpClient.GetAsync($"{_archiveRawBaseUrl}/latest.json", token);
                if (!latestRes.IsSuccessStatusCode) return;

                var latestJson = await latestRes.Content.ReadAsStringAsync(token);
                if (!TryValidateDocument(latestJson, out _)) return;

                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                await WriteJsonAtomicAsync(outPath, latestJson);
                AppendLog($"[원격 동기화] latest.json 반영 완료 (LastUpdate: {remoteLastUpdate})");
                return;
            }

            if (idxRes.StatusCode == HttpStatusCode.NotFound)
            {
                using var latestRes = await SharedHttpClient.GetAsync($"{_archiveRawBaseUrl}/latest.json", token);
                if (!latestRes.IsSuccessStatusCode) return;

                var latestJson = await latestRes.Content.ReadAsStringAsync(token);
                if (!TryValidateDocument(latestJson, out var doc)) return;

                if (IsRemoteNewer(doc!.LastUpdate, localLastUpdate))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                    await WriteJsonAtomicAsync(outPath, latestJson);
                    AppendLog($"[원격 동기화] index.json 부재 폴백으로 latest.json 반영 완료 ({doc.LastUpdate})");
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[원격 동기화 스킵] {ex.Message}");
        }
    }

    private static async Task<string> ReadLocalLastUpdateAsync(string path)
    {
        if (!File.Exists(path)) return string.Empty;
        try
        {
            var json = await File.ReadAllTextAsync(path, Encoding.UTF8);
            return TryValidateDocument(json, out var doc) ? doc!.LastUpdate : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool TryValidateDocument(string json, out EtaRankingDocument? doc)
    {
        doc = null;
        try
        {
            doc = JsonSerializer.Deserialize<EtaRankingDocument>(json);
            return doc is not null
                   && !string.IsNullOrWhiteSpace(doc.LastUpdate)
                   && doc.Servers is not null
                   && doc.Servers.ContainsKey("하이아칸")
                   && doc.Servers.ContainsKey("네냐플");
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRemoteNewer(string? remote, string local)
    {
        if (string.IsNullOrWhiteSpace(remote)) return false;
        if (string.IsNullOrWhiteSpace(local)) return true;

        if (TryParseLastUpdate(remote, out var rDt) && TryParseLastUpdate(local, out var lDt))
        {
            return rDt > lDt;
        }

        return string.CompareOrdinal(remote.Trim(), local.Trim()) > 0;
    }

    private async Task<bool> ShouldCrawlAsync(string outPath)
    {
        if (!File.Exists(outPath))
        {
            AppendLog("기존 결과 파일이 없어 크롤링을 실행합니다.");
            return true;
        }

        try
        {
            var json = await File.ReadAllTextAsync(outPath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<EtaRankingDocument>(json);
            if (doc is null || string.IsNullOrWhiteSpace(doc.LastUpdate))
            {
                AppendLog("기존 파일의 LastUpdate 값이 없어 크롤링을 실행합니다.");
                return true;
            }

            if (!TryParseLastUpdate(doc.LastUpdate, out var lastUpdate))
            {
                AppendLog($"기존 파일의 LastUpdate('{doc.LastUpdate}')를 해석할 수 없어 크롤링을 실행합니다.");
                return true;
            }

            var nextCrawlTime = lastUpdate.Date.AddDays(1).AddHours(8).AddMinutes(30);
            var now = DateTime.Now;

            if (now < nextCrawlTime)
            {
                var remaining = nextCrawlTime - now;
                var totalHours = (int)remaining.TotalHours;
                AppendLog(
                    $"갱신 주기 미도달로 크롤링을 취소(건너뜀)합니다. " +
                    $"(LastUpdate: {lastUpdate:yyyy-MM-dd HH:mm:ss}, 다음 가능: {nextCrawlTime:yyyy-MM-dd HH:mm:ss}, 남은 시간: {totalHours}시간 {remaining.Minutes}분)");
                return false;
            }

            AppendLog(
                $"갱신 주기 경과로 크롤링을 실행합니다. " +
                $"(LastUpdate: {lastUpdate:yyyy-MM-dd HH:mm:ss}, 기준 시각: {now:yyyy-MM-dd HH:mm:ss})");
            return true;
        }
        catch (Exception ex)
        {
            AppendLog($"기존 파일 확인 중 오류({ex.Message})로 크롤링을 실행합니다.");
            return true;
        }
    }

    private static bool TryParseLastUpdate(string raw, out DateTime parsed)
    {
        string[] formats =
        [
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd"
        ];

        if (DateTime.TryParseExact(
                raw.Trim(),
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out parsed))
        {
            return true;
        }

        return DateTime.TryParse(
            raw.Trim(),
            CultureInfo.CurrentCulture,
            DateTimeStyles.AssumeLocal,
            out parsed);
    }

    private void RequestStop()
    {
        if (_cts == null || _cts.IsCancellationRequested) return;

        _btnStop.Enabled = false;
        _lblStatus.Text = "중지 요청됨... 브라우저 종료 중";
        _cts.Cancel();
        AppendLog("사용자 중지 요청이 접수되었습니다.");

        var ctx = _activeContext;
        var browser = _activeBrowser;
        if (ctx != null || browser != null)
        {
            _ = Task.Run(async () =>
            {
                try { if (ctx != null) await ctx.CloseAsync(); } catch { }
                try { if (browser != null) await browser.CloseAsync(); } catch { }
            });
        }
    }

    private async Task StartAsync()
    {
        SaveSettings(showLog: false);

        _shouldExitAfterFinish = false;
        _btnStart.Enabled = false;
        _btnStop.Enabled = true;
        _txtOutputDir.Enabled = false;
        _btnBrowse.Enabled = false;

        _txtLog.Clear();
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Maximum = Servers.Length;
        _progress.Value = 0;
        _lblStatus.Text = "원격 동기화 및 갱신 주기 확인 중...";
        _lblCount.Text = "누적: 0건";

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        try
        {
            var baseDir = GetNormalizedBaseDir();
            var outPath = GetRemoteOutputPath(baseDir);

            await SyncRemoteIfNewerAsync(outPath, token);

            if (!await ShouldCrawlAsync(outPath))
            {
                SetProgressValue(Servers.Length, Servers.Length);
                _lblStatus.Text = "취소됨 (갱신 주기 미도달)";
                LaunchOverlayAndExit(baseDir);
                return;
            }

            await RunCrawlerAsync(outPath, token);
            if (!token.IsCancellationRequested)
            {
                SetProgressValue(Servers.Length, Servers.Length);
                _lblStatus.Text = "완료";
                AppendLog("전체 수집, 캐릭터 분류 및 저장이 완료되었습니다.");
                LaunchOverlayAndExit(baseDir);
            }
            else
            {
                SetProgressValue(0, Servers.Length);
                _lblStatus.Text = "중지됨";
                AppendLog("작업이 중지되었습니다.");
            }
        }
        catch (OperationCanceledException)
        {
            SetProgressValue(0, Servers.Length);
            _lblStatus.Text = "중지됨";
            AppendLog("작업이 중지되었습니다.");
        }
        catch (Exception ex) when (token.IsCancellationRequested &&
                                  ex.Message.Contains("Process exited", StringComparison.OrdinalIgnoreCase))
        {
            SetProgressValue(0, Servers.Length);
            _lblStatus.Text = "중지됨";
            AppendLog("브라우저 종료로 작업이 중지되었습니다.");
        }
        catch (Exception ex)
        {
            SetProgressValue(0, Servers.Length);
            _lblStatus.Text = token.IsCancellationRequested ? "중지됨" : "오류 발생";
            AppendLog($"[오류] {ex}");
        }
        finally
        {
            _activeContext = null;
            _activeBrowser = null;
            _cts.Dispose();
            _cts = null;

            if (_shouldExitAfterFinish)
            {
                Close();
            }
            else
            {
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
                _txtOutputDir.Enabled = true;
                _btnBrowse.Enabled = true;
            }
        }
    }

    private static bool IsMissingBrowserError(Exception ex)
    {
        var msg = ex.ToString();
        return msg.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("playwright install", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPlaywrightChromiumInstalled()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pwRoot = Path.Combine(localAppData, "ms-playwright");
        if (!Directory.Exists(pwRoot)) return false;

        try
        {
            return Directory.EnumerateDirectories(pwRoot, "chromium-*")
                .Any(dir => File.Exists(Path.Combine(dir, "chrome-win", "chrome.exe"))
                          || File.Exists(Path.Combine(dir, "chrome-win64", "chrome.exe")));
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> TryInstallPlaywrightChromiumAsync(CancellationToken token)
    {
        await PlaywrightInstallLock.WaitAsync(token);
        try
        {
            if (HasPlaywrightChromiumInstalled())
            {
                return true;
            }

            SetStatus("Playwright Chromium 브라우저 설치 중...");
            AppendLog("[Playwright] Chromium 브라우저가 없어 자동 설치를 시작합니다...");

            int exitCode = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return Microsoft.Playwright.Program.Main(["install", "chromium"]);
            }, token);

            if (exitCode == 0 && HasPlaywrightChromiumInstalled())
            {
                AppendLog("[Playwright] Chromium 설치가 완료되었습니다.");
                return true;
            }

            AppendLog($"[Playwright] Chromium 자동 설치가 완료되지 않았습니다. (exitCode={exitCode})");
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppendLog($"[Playwright] Chromium 자동 설치 실패: {ex.Message}");
            return false;
        }
        finally
        {
            PlaywrightInstallLock.Release();
        }
    }

    private async Task<(IBrowserContext Context, IBrowser? Browser)> LaunchBrowserSessionAsync(
        IPlaywright playwright,
        string userDataDir,
        CancellationToken token)
    {
        var persistentOpts = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            Locale = "ko-KR",
            ViewportSize = new ViewportSize { Width = 480, Height = 0 }
        };

        try
        {
            var ctx = await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, persistentOpts);
            return (ctx, null);
        }
        catch (Exception ex) when (IsMissingBrowserError(ex))
        {
            AppendLog("PersistentContext 실행 실패(브라우저 미설치) -> Chromium 설치 시도");
            if (await TryInstallPlaywrightChromiumAsync(token))
            {
                try
                {
                    var ctx = await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, persistentOpts);
                    return (ctx, null);
                }
                catch (Exception retryEx)
                {
                    AppendLog($"설치 후 PersistentContext 재시도 실패({retryEx.Message}) -> 일반 브라우저로 재시도");
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"PersistentContext 실행 실패({ex.Message}) -> 일반 브라우저로 재시도");
        }

        try
        {
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = false
            });
            var ctx = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "ko-KR",
                ViewportSize = new ViewportSize { Width = 480, Height = 0 }
            });
            return (ctx, browser);
        }
        catch (Exception ex) when (IsMissingBrowserError(ex))
        {
            if (await TryInstallPlaywrightChromiumAsync(token))
            {
                var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = false
                });
                var ctx = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    Locale = "ko-KR",
                    ViewportSize = new ViewportSize { Width = 480, Height = 0 }
                });
                return (ctx, browser);
            }
        }

        foreach (var channel in new[] { "msedge", "chrome" })
        {
            try
            {
                AppendLog($"[브라우저 폴백] 시스템 {channel} 채널로 실행을 시도합니다.");
                var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = false,
                    Channel = channel
                });
                var ctx = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    Locale = "ko-KR",
                    ViewportSize = new ViewportSize { Width = 480, Height = 0 }
                });
                return (ctx, browser);
            }
            catch (Exception ex)
            {
                AppendLog($"[브라우저 폴백 실패] {channel}: {ex.Message}");
            }
        }

        throw new InvalidOperationException("Playwright Chromium 설치 및 시스템 브라우저(Edge/Chrome) 실행에 모두 실패했습니다.");
    }

    private async Task RunCrawlerAsync(string outPath, CancellationToken token)
    {
        const int allCharCode = 99;
        const int pageSize = 255;
        const int maxPages = 300;

        var userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EtaRankingCrawler",
            "pw_profile");
        Directory.CreateDirectory(userDataDir);
        CleanupStaleLocks(userDataDir);

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        AppendLog($"출력 대상: {outPath}");

        int doneServers = 0;
        int totalCollected = 0;

        SetProgressMarquee(true);

        using var playwright = await Playwright.CreateAsync();

        var (context, browser) = await LaunchBrowserSessionAsync(playwright, userDataDir, token);
        _activeBrowser = browser;
        _activeContext = context;

        try
        {
            await context.RouteAsync("**/*", async route =>
            {
                if (token.IsCancellationRequested)
                {
                    try { await route.AbortAsync(); } catch { }
                    return;
                }

                var req = route.Request;
                var type = req.ResourceType;
                var url = req.Url;

                if (type is "image" or "media" or "font" or "object" ||
                    url.Contains(".swf", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("flash", StringComparison.OrdinalIgnoreCase))
                {
                    try { await route.AbortAsync(); } catch { }
                    return;
                }

                try { await route.ContinueAsync(); } catch { }
            });

            await context.AddInitScriptAsync(@"() => {
                document.addEventListener('contextmenu', (e) => {
                    if (e.target && e.target.closest && e.target.closest('img, canvas, video, audio, object, embed')) {
                        e.preventDefault();
                    }
                }, true);

                document.addEventListener('dragstart', (e) => {
                    if (e.target && e.target.closest && e.target.closest('img, a')) {
                        e.preventDefault();
                    }
                }, true);

                document.addEventListener('click', (e) => {
                    const link = e.target && e.target.closest ? e.target.closest('a[download]') : null;
                    if (link) {
                        link.removeAttribute('download');
                        e.preventDefault();
                    }
                }, true);

                const blockMediaAndFlash = (root) => {
                    if (!root || !root.querySelectorAll) return;
                    root.querySelectorAll('object, embed, video, audio').forEach((el) => {
                        const type = (el.getAttribute('type') || '').toLowerCase();
                        const data = (el.getAttribute('data') || el.getAttribute('src') || '').toLowerCase();
                        if (el.tagName === 'VIDEO' || el.tagName === 'AUDIO') {
                            try { el.pause(); } catch {}
                            el.removeAttribute('autoplay');
                            el.removeAttribute('src');
                            el.preload = 'none';
                        } else if (el.tagName === 'OBJECT' || el.tagName === 'EMBED' ||
                                   type.includes('flash') || data.includes('.swf')) {
                            el.remove();
                        }
                    });
                };

                if (typeof HTMLMediaElement !== 'undefined') {
                    HTMLMediaElement.prototype.play = function () {
                        try { this.pause(); } catch {}
                        return Promise.reject(new DOMException('Media playback is disabled.', 'NotAllowedError'));
                    };
                }

                const observer = new MutationObserver((mutations) => {
                    for (const m of mutations) {
                        for (const node of m.addedNodes) {
                            if (node && node.nodeType === 1) {
                                blockMediaAndFlash(node);
                            }
                        }
                    }
                });

                document.addEventListener('DOMContentLoaded', () => {
                    blockMediaAndFlash(document);
                    observer.observe(document.documentElement, { childList: true, subtree: true });
                });
            }");

            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            var serversMap = new Dictionary<string, List<EtaRankingEntry>>();
            var latestUpdate = "";

            foreach (var srv in Servers)
            {
                token.ThrowIfCancellationRequested();

                var collected = new Dictionary<(int CharacterCode, string UserId), EtaRankingEntry>();

                for (int p = 1; p <= maxPages; p++)
                {
                    if (token.IsCancellationRequested) break;

                    SetStatus($"[{srv.Name}] 전체(cc={allCharCode}, size={pageSize}) - {p}페이지 수집 중...");

                    var url = $"https://tales.nexon.com/Community/Ranking/EtaRank?sc={srv.Code}&cc={allCharCode}&pagesize={pageSize}&page={p}";
                    await page.GotoAsync(url, new PageGotoOptions
                    {
                        WaitUntil = WaitUntilState.DOMContentLoaded,
                        Timeout = 30000
                    });

                    try
                    {
                        await page.WaitForSelectorAsync(
                            ".rank_wrap .rank_table.eta tbody tr, .rank_wrap .rank_table.eta td.col_noresult",
                            new PageWaitForSelectorOptions { Timeout = 7000 });
                    }
                    catch (TimeoutException)
                    {
                    }

                    var extract = await ExtractPageAsync(page, allCharCode);

                    if (!string.IsNullOrWhiteSpace(extract.LastUpdate) &&
                        string.CompareOrdinal(extract.LastUpdate, latestUpdate) > 0)
                    {
                        latestUpdate = extract.LastUpdate;
                    }

                    if (extract.IsEmpty || extract.Rows.Count == 0)
                    {
                        AppendLog(
                            $"[{srv.Name}] page {p}: 종료/0건 " +
                            $"(challenge={extract.ChallengeDetected}, len={extract.BodyLength}, title={extract.Title}, url={page.Url})");
                        break;
                    }

                    int added = 0;
                    foreach (var row in extract.Rows)
                    {
                        var key = (row.CharacterCode, row.UserId);
                        if (collected.TryAdd(key, row))
                        {
                            added++;
                        }
                    }

                    totalCollected += added;
                    SetCount(totalCollected);
                    AppendLog($"[{srv.Name}] page {p}: +{added}건 (서버 누적 {collected.Count}건)");

                    if (p < maxPages)
                    {
                        await Task.Delay(150, token);
                    }
                }

                var grouped = collected.Values
                    .GroupBy(x => x.CharacterCode)
                    .OrderBy(g => g.Key)
                    .ToList();

                var rankedEntries = new List<EtaRankingEntry>(collected.Count);
                var summaryParts = new List<string>();
                foreach (var group in grouped)
                {
                    int rank = 1;
                    foreach (var item in group)
                    {
                        rankedEntries.Add(item with { Rank = rank++ });
                    }

                    var charName = CharacterNames.GetValueOrDefault(group.Key, $"cc={group.Key}");
                    summaryParts.Add($"{charName}({group.Key}):{rank - 1}");
                }

                serversMap[srv.Name] = rankedEntries;
                AppendLog($"[{srv.Name}] 분류 및 Rank 부여 완료 ({rankedEntries.Count}건) -> {string.Join(", ", summaryParts)}");

                doneServers++;
                SetProgressValue(doneServers, Servers.Length);

                if (token.IsCancellationRequested) break;
            }

            _activeContext = null;
            _activeBrowser = null;

            DateTime now = DateTime.Now;
            var output = new EtaRankingDocument(
                CollectDate: now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                LastUpdate: string.IsNullOrWhiteSpace(latestUpdate)
                    ? now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : latestUpdate,
                Servers: serversMap
            );

            var json = JsonSerializer.Serialize(output, JsonOptions);
            await WriteJsonAtomicAsync(outPath, json);
            AppendLog($"저장 완료(덮어쓰기): {outPath}");
        }
        finally
        {
            _activeContext = null;
            _activeBrowser = null;
            try { await context.CloseAsync(); } catch { }
            if (browser != null)
            {
                try { await browser.CloseAsync(); } catch { }
            }
        }
    }

    private static void CleanupStaleLocks(string profileDir)
    {
        foreach (var name in new[] { "SingletonLock", "SingletonCookie", "SingletonSocket" })
        {
            var path = Path.Combine(profileDir, name);
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    private static async Task<PageExtract> ExtractPageAsync(IPage page, int fallbackCharCode)
    {
        var raw = await page.EvaluateAsync<JsonElement>(@"() => {
            const wrap = document.querySelector('.rank_wrap') ?? document.body;
            const bodyText = wrap?.innerText ?? document.body?.innerText ?? '';
            const challenge = (document.body?.innerText ?? '').includes('보안 검사');
            const title = document.title ?? '';
            const bodyLength = bodyText.length;
            const update = wrap?.querySelector('.rank_header.eta dl.dl_update dd, dl.dl_update dd')?.textContent?.trim() ?? '';
            const noResult = !!wrap?.querySelector('.rank_table.eta td.col_noresult')
                || bodyText.includes('랭킹 정보가 없습니다.');

            const rows = [];
            for (const tr of document.querySelectorAll('.rank_wrap .rank_table.eta tbody tr')) {
                if (tr.querySelector('td.col_noresult')) continue;

                const rankText = (tr.querySelector('.col_rank .number')?.textContent ?? '').replace(/,/g, '').trim();
                const img = tr.querySelector('.col_char img');
                const imgSrc = img?.getAttribute('src') ?? '';
                const imgAlt = img?.getAttribute('alt')?.trim() ?? '';
                const match = imgSrc.match(/char_t(\d+)/);
                const parsedCode = match ? Number.parseInt(match[1], 10) : Number.NaN;

                const charName = (tr.querySelector('.col_char .charname')?.textContent ?? '').trim() || imgAlt;
                const nickName = (tr.querySelector('.col_char .nickname')?.textContent ?? '').trim();
                const levelText = (tr.querySelector('.col_level')?.textContent ?? '').replace(/,/g, '').trim();
                const pointText = (tr.querySelector('.col_point')?.textContent ?? '').replace(/,/g, '').trim();

                const rank = Number.parseInt(rankText, 10);
                if (!Number.isFinite(rank)) continue;

                const level = Number.parseInt(levelText, 10);
                const essence = Number(pointText);
                const userId = nickName || charName;

                rows.push({
                    characterCode: Number.isFinite(parsedCode) ? parsedCode : null,
                    rank,
                    userId,
                    level: Number.isFinite(level) ? level : 0,
                    essence: Number.isFinite(essence) ? Math.trunc(essence) : 0
                });
            }

            return { lastUpdate: update, isEmpty: noResult, challengeDetected: challenge, bodyLength, title, rows };
        }");

        var rowsList = new List<EtaRankingEntry>();
        foreach (var el in raw.GetProperty("rows").EnumerateArray())
        {
            var codeProp = el.GetProperty("characterCode");
            int charCode = codeProp.ValueKind == JsonValueKind.Number
                ? codeProp.GetInt32()
                : fallbackCharCode;

            rowsList.Add(new EtaRankingEntry(
                CharacterCode: charCode,
                Rank: el.GetProperty("rank").GetInt32(),
                UserId: el.GetProperty("userId").GetString() ?? "",
                Level: el.GetProperty("level").GetInt32(),
                Essence: el.GetProperty("essence").GetInt64()
            ));
        }

        return new PageExtract(
            LastUpdate: raw.GetProperty("lastUpdate").GetString() ?? "",
            IsEmpty: raw.GetProperty("isEmpty").GetBoolean(),
            ChallengeDetected: raw.GetProperty("challengeDetected").GetBoolean(),
            BodyLength: raw.GetProperty("bodyLength").GetInt32(),
            Title: raw.GetProperty("title").GetString() ?? "",
            Rows: rowsList
        );
    }

    private static async Task WriteJsonAtomicAsync(string targetPath, string content)
    {
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        try
        {
            await File.WriteAllTextAsync(tempPath, content, utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private void SetStatus(string text) => RunOnUi(() => _lblStatus.Text = text);
    private void SetCount(int count) => RunOnUi(() => _lblCount.Text = $"누적: {count:N0}건");
    private void SetProgressMarquee(bool enabled) => RunOnUi(() =>
    {
        _progress.Style = enabled ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _progress.MarqueeAnimationSpeed = enabled ? 30 : 0;
    });
    private void SetProgressValue(int value, int max) => RunOnUi(() =>
    {
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.MarqueeAnimationSpeed = 0;
        _progress.Maximum = Math.Max(1, max);
        _progress.Value = Math.Clamp(value, 0, _progress.Maximum);
    });
    private void AppendLog(string message) => RunOnUi(() =>
    {
        _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    });

    private void RunOnUi(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }
}