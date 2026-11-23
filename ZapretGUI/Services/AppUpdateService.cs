using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretGUI.Services;

/// <summary>
/// Результат проверки обновлений на GitHub Releases.
/// </summary>
public sealed record AppUpdateInfo(
    bool UpdateAvailable,
    string? LatestVersion,
    string? DownloadUrl,
    string? ReleaseNotes,
    DateTimeOffset? PublishedAt,
    long? AssetSizeBytes,
    string? ErrorMessage = null);

/// <summary>
/// Сервис проверки, загрузки и безопасного применения самообновления
/// для single-file self-contained приложения ZapretDesktop (.NET 10 / C# 13).
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    private const string ExpectedExecutableName = "ZapretDesktop.exe";
    private const string FallbackCurrentVersion = "2.1.0";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public string CurrentVersion { get; }

    public AppUpdateService(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(15)
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromMinutes(5)
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }

        CurrentVersion = ResolveCurrentVersion();
    }

    /// <summary>
    /// Запрашивает последний релиз из GitHub API, сверяет версию и находит exe-ассет.
    /// </summary>
    public async Task<AppUpdateInfo> CheckForUpdateAsync(
        string owner,
        string repo,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);

        var url = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd($"ZapretDesktop/{CurrentVersion}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new AppUpdateInfo(
                    UpdateAvailable: false,
                    LatestVersion: null,
                    DownloadUrl: null,
                    ReleaseNotes: null,
                    PublishedAt: null,
                    AssetSizeBytes: null,
                    ErrorMessage: "В репозитории ещё нет опубликованных релизов.");
            }

            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            // Пропускаем черновики
            if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
            {
                return new AppUpdateInfo(
                    UpdateAvailable: false,
                    LatestVersion: null,
                    DownloadUrl: null,
                    ReleaseNotes: null,
                    PublishedAt: null,
                    AssetSizeBytes: null,
                    ErrorMessage: "Последний найденный релиз помечен как черновик.");
            }

            var tagName = root.TryGetProperty("tag_name", out var tagProp)
                ? tagProp.GetString()?.Trim()
                : null;

            if (string.IsNullOrWhiteSpace(tagName))
            {
                return new AppUpdateInfo(
                    UpdateAvailable: false,
                    LatestVersion: null,
                    DownloadUrl: null,
                    ReleaseNotes: null,
                    PublishedAt: null,
                    AssetSizeBytes: null,
                    ErrorMessage: "Тег версии в ответе GitHub отсутствует.");
            }

            var releaseNotes = root.TryGetProperty("body", out var bodyProp)
                ? bodyProp.GetString()?.Trim()
                : null;

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pubProp) &&
                pubProp.TryGetDateTimeOffset(out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            // Поиск исполняемого файла в assets
            string? downloadUrl = null;
            long? assetSize = null;

            if (root.TryGetProperty("assets", out var assetsArray) &&
                assetsArray.ValueKind == JsonValueKind.Array)
            {
                JsonElement? fallbackExeAsset = null;

                foreach (var asset in assetsArray.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameProp)
                        ? nameProp.GetString()
                        : null;

                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (string.Equals(name, ExpectedExecutableName, StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp)
                            ? urlProp.GetString()
                            : null;

                        if (asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var sizeVal))
                            assetSize = sizeVal;

                        break;
                    }

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fallbackExeAsset is null)
                    {
                        fallbackExeAsset = asset;
                    }
                }

                if (downloadUrl is null && fallbackExeAsset.HasValue)
                {
                    downloadUrl = fallbackExeAsset.Value.TryGetProperty("browser_download_url", out var urlProp)
                        ? urlProp.GetString()
                        : null;

                    if (fallbackExeAsset.Value.TryGetProperty("size", out var sizeProp) &&
                        sizeProp.TryGetInt64(out var sizeVal))
                    {
                        assetSize = sizeVal;
                    }
                }
            }

            var isNewer = IsNewerVersion(tagName, CurrentVersion);

            return new AppUpdateInfo(
                UpdateAvailable: isNewer,
                LatestVersion: tagName.TrimStart('v', 'V'),
                DownloadUrl: downloadUrl,
                ReleaseNotes: releaseNotes,
                PublishedAt: publishedAt,
                AssetSizeBytes: assetSize,
                ErrorMessage: isNewer && string.IsNullOrWhiteSpace(downloadUrl)
                    ? $"Новая версия {tagName} доступна, но файл '{ExpectedExecutableName}' не найден в assets релиза."
                    : null);
        }
        catch (HttpRequestException ex)
        {
            return new AppUpdateInfo(
                UpdateAvailable: false,
                LatestVersion: null,
                DownloadUrl: null,
                ReleaseNotes: null,
                PublishedAt: null,
                AssetSizeBytes: null,
                ErrorMessage: $"Сетевая ошибка при проверке обновлений: {ex.Message}");
        }
        catch (JsonException ex)
        {
            return new AppUpdateInfo(
                UpdateAvailable: false,
                LatestVersion: null,
                DownloadUrl: null,
                ReleaseNotes: null,
                PublishedAt: null,
                AssetSizeBytes: null,
                ErrorMessage: $"Ошибка парсинга ответа GitHub API: {ex.Message}");
        }
    }

    /// <summary>
    /// Потоково загружает новый исполняемый файл во временный .part-файл,
    /// проверяет размер и заголовок PE (MZ), после чего перемещает в destinationPath.
    /// </summary>
    public async Task DownloadUpdateAsync(
        string downloadUrl,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var destinationDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destinationDir))
        {
            Directory.CreateDirectory(destinationDir);
        }

        var partPath = destinationPath + ".part";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            request.Headers.UserAgent.ParseAdd($"ZapretDesktop/{CurrentVersion}");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content
                .ReadAsStreamAsync(ct)
                .ConfigureAwait(false);

            await using (var fileStream = new FileStream(
                partPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                double lastReportedPercent = -1;

                progress?.Report(0);

                while (true)
                {
                    var bytesRead = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (bytesRead == 0)
                        break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    totalRead += bytesRead;

                    if (totalBytes is > 0)
                    {
                        var percent = Math.Clamp((double)totalRead * 100.0 / totalBytes.Value, 0.0, 100.0);
                        if (percent - lastReportedPercent >= 0.5 || percent >= 100.0)
                        {
                            lastReportedPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);

                if (totalRead == 0 || (totalBytes is > 0 && totalRead != totalBytes.Value))
                {
                    throw new IOException("Загрузка файла обновления завершилась не полностью.");
                }
            }

            if (!IsValidWindowsExecutable(partPath))
            {
                throw new InvalidDataException(
                    "Скачанный файл не является корректным исполняемым файлом Windows (отсутствует заголовок MZ).");
            }

            File.Move(partPath, destinationPath, overwrite: true);
            progress?.Report(100.0);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    /// <summary>
    /// Генерирует и запускает внешний PowerShell-скрипт обновления, который:
    /// 1) ждёт завершения текущего процесса по PID;
    /// 2) безопасно заменяет single-file ZapretDesktop.exe (с откатом при сбое);
    /// 3) запускает обновлённое приложение от имени администратора и самоудаляется.
    /// Возвращает false, если пользователь отменил запрос UAC.
    /// </summary>
    public bool ApplyUpdateAndRestart(string newExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newExePath);

        if (!File.Exists(newExePath))
            throw new FileNotFoundException("Файл обновления не найден.", newExePath);

        if (!IsValidWindowsExecutable(newExePath))
            throw new InvalidDataException("Файл обновления повреждён или не является исполняемым файлом.");

        var currentExePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
            throw new InvalidOperationException("Не удалось определить путь к текущему исполняемому файлу.");

        var workDir = Path.GetDirectoryName(currentExePath) ?? AppContext.BaseDirectory;
        var currentPid = Environment.ProcessId;

        var updaterDir = Path.Combine(Path.GetTempPath(), "ZapretDesktop_Update");
        Directory.CreateDirectory(updaterDir);

        var scriptPath = Path.Combine(updaterDir, $"apply_update_{Guid.NewGuid():N}.ps1");
        var scriptContent = BuildUpdaterPowerShellScript(
            targetPid: currentPid,
            currentExePath: currentExePath,
            newExePath: newExePath,
            workingDirectory: workDir);

        File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var isElevated = IsCurrentProcessElevated();
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            WorkingDirectory = updaterDir,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (isElevated)
        {
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
        }
        else
        {
            psi.UseShellExecute = true;
            psi.Verb = "runas";
        }

        try
        {
            var proc = Process.Start(psi);
            return proc is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            TryDeleteFile(scriptPath);
            return false;
        }
    }

    private static string BuildUpdaterPowerShellScript(
        int targetPid,
        string currentExePath,
        string newExePath,
        string workingDirectory)
    {
        var escapedCurrentExe = EscapePsSingleQuoted(currentExePath);
        var escapedNewExe = EscapePsSingleQuoted(newExePath);
        var escapedWorkDir = EscapePsSingleQuoted(workingDirectory);
        var escapedBackupExe = EscapePsSingleQuoted(currentExePath + ".bak");

        return $$"""
            $ErrorActionPreference = 'Stop'

            $TargetPid  = {{targetPid}}
            $TargetExe  = '{{escapedCurrentExe}}'
            $NewExe     = '{{escapedNewExe}}'
            $BackupExe  = '{{escapedBackupExe}}'
            $WorkDir    = '{{escapedWorkDir}}'

            function Cleanup-Script {
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
            }

            try {
                # 1. Ожидаем завершения текущего процесса ZapretDesktop по PID (до 30 секунд)
                $waitDeadline = (Get-Date).AddSeconds(30)
                while ((Get-Date) -lt $waitDeadline) {
                    $running = Get-Process -Id $TargetPid -ErrorAction SilentlyContinue
                    if ($null -eq $running) {
                        break
                    }
                    Start-Sleep -Milliseconds 250
                }

                Start-Sleep -Milliseconds 600

                if (-not (Test-Path -LiteralPath $NewExe)) {
                    throw "Файл обновления не найден: $NewExe"
                }

                # 2. Создаём резервную копию текущего exe на случай сбоя копирования
                if (Test-Path -LiteralPath $TargetExe) {
                    Copy-Item -LiteralPath $TargetExe -Destination $BackupExe -Force -ErrorAction SilentlyContinue
                }

                # 3. Заменяем файл с повторами
                $replaced = $false
                for ($attempt = 1; $attempt -le 25; $attempt++) {
                    try {
                        Copy-Item -LiteralPath $NewExe -Destination $TargetExe -Force
                        $replaced = $true
                        break
                    }
                    catch {
                        Start-Sleep -Milliseconds 400
                    }
                }

                if (-not $replaced) {
                    if (Test-Path -LiteralPath $BackupExe) {
                        Copy-Item -LiteralPath $BackupExe -Destination $TargetExe -Force -ErrorAction SilentlyContinue
                    }
                    throw "Не удалось заменить файл $TargetExe"
                }

                # 4. Очищаем временные файлы
                Remove-Item -LiteralPath $NewExe -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $BackupExe -Force -ErrorAction SilentlyContinue

                # 5. Запускаем обновлённый ZapretDesktop от имени администратора
                Start-Process -FilePath $TargetExe -WorkingDirectory $WorkDir -Verb RunAs
            }
            catch {
                if (Test-Path -LiteralPath $TargetExe) {
                    Start-Process -FilePath $TargetExe -WorkingDirectory $WorkDir -Verb RunAs -ErrorAction SilentlyContinue
                }
            }
            finally {
                Cleanup-Script
            }
            """;
    }

    private static string ResolveCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+');
            var clean = (plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion).Trim().TrimStart('v', 'V');
            if (TryParseNormalizedVersion(clean, out _))
                return clean;
        }

        var asmVersion = assembly.GetName().Version;
        if (asmVersion is not null)
            return $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}";

        return FallbackCurrentVersion;
    }

    private static bool IsNewerVersion(string latestRaw, string currentRaw)
    {
        if (TryParseNormalizedVersion(latestRaw, out var latestVer) &&
            TryParseNormalizedVersion(currentRaw, out var currentVer))
        {
            return latestVer > currentVer;
        }

        var normalizedLatest = latestRaw.Trim().TrimStart('v', 'V');
        var normalizedCurrent = currentRaw.Trim().TrimStart('v', 'V');
        return !string.Equals(normalizedLatest, normalizedCurrent, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseNormalizedVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cleaned = raw.Trim().TrimStart('v', 'V');
        var suffixIdx = cleaned.IndexOfAny(['-', '+']);
        if (suffixIdx >= 0)
            cleaned = cleaned[..suffixIdx];

        if (!Version.TryParse(cleaned, out var parsed))
            return false;

        version = new Version(
            parsed.Major,
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));

        return true;
    }

    private static bool IsValidWindowsExecutable(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 1024)
                return false;

            Span<byte> header = stackalloc byte[2];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Read(header) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
