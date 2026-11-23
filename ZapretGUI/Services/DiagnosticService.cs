using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZapretGUI.Models;

namespace ZapretGUI.Services;

public class DiagnosticService
{
    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(3.5),
        PooledConnectionLifetime = TimeSpan.Zero,
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(4.5)
    };

    static DiagnosticService()
    {
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd(
            "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
    }

    public static List<TestTarget> CreateDefaultTargets() => new()
    {
        new TestTarget
        {
            Icon = "🎙️",
            IconGeometry = "M 8 2 C 6.9 2 6 2.9 6 4 L 6 8 C 6 9.1 6.9 10 8 10 C 9.1 10 10 9.1 10 8 L 10 4 C 10 2.9 9.1 2 8 2 Z M 3.5 7.5 C 3.5 9.7 5.2 11.6 7.3 11.9 L 7.3 14 L 5.5 14 L 5.5 15.5 L 10.5 15.5 L 10.5 14 L 8.7 14 L 8.7 11.9 C 10.8 11.6 12.5 9.7 12.5 7.5 L 11 7.5 C 11 9.2 9.7 10.5 8 10.5 C 6.3 10.5 5 9.2 5 7.5 Z",
            IconColor = "#818CF8", IconBgColor = "#22818CF8",
            Name = "Discord Gateway",
            Url = "wss://gateway.discord.gg/?v=10&encoding=json",
            EndpointDisplay = "wss://gateway.discord.gg",
            Category = "Discord",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "WSS-рукопожатие (голосовой UDP отдельно)"
        },
        new TestTarget
        {
            Icon = "💬",
            IconGeometry = "M 2 3 C 2 2.4 2.4 2 3 2 L 13 2 C 13.6 2 14 2.4 14 3 L 14 11 C 14 11.6 13.6 12 13 12 L 5 12 L 2 15 Z",
            IconColor = "#818CF8", IconBgColor = "#22818CF8",
            Name = "Discord CDN",
            Url = "https://discord.com",
            SecondaryUrl = "https://cdn.discordapp.com",
            EndpointDisplay = "discord.com / cdn",
            Category = "Discord",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Веб-приложение и CDN"
        },
        new TestTarget
        {
            Icon = "🎬",
            IconGeometry = "M 2 3 C 2 2.4 2.4 2 3 2 L 13 2 C 13.6 2 14 2.4 14 3 L 14 13 C 14 13.6 13.6 14 13 14 L 3 14 C 2.4 14 2 13.6 2 13 Z M 6.5 5 L 11 8 L 6.5 11 Z",
            IconColor = "#F87171", IconBgColor = "#22F87171",
            Name = "YouTube CDN",
            Url = "https://redirector.googlevideo.com/report_mapping",
            EndpointDisplay = "googlevideo.com",
            Category = "YouTube",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Узел кэша (не замер 4K-потока)"
        },
        new TestTarget
        {
            Icon = "📺",
            IconGeometry = "M 1 2 C 1 1.4 1.4 1 2 1 L 14 1 C 14.6 1 15 1.4 15 2 L 15 11 C 15 11.6 14.6 12 14 12 L 2 12 C 1.4 12 1 11.6 1 11 Z M 5.5 13.5 L 10.5 13.5 L 10.5 15 L 5.5 15 Z M 7.2 12 L 7.2 13.5 L 8.8 13.5 L 8.8 12 Z",
            IconColor = "#F87171", IconBgColor = "#22F87171",
            Name = "YouTube Web",
            Url = "https://www.youtube.com",
            SecondaryUrl = "https://i.ytimg.com/generate_204",
            EndpointDisplay = "youtube.com / i.ytimg",
            Category = "YouTube",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Основной сайт и превью"
        },
        new TestTarget
        {
            Icon = "🎮",
            IconGeometry = "M 4 4 C 2.5 4 1.5 5.5 1.5 7.5 C 1.5 9.5 2.5 12 4 12 C 4.8 12 5.5 11.3 6 10.5 L 10 10.5 C 10.5 11.3 11.2 12 12 12 C 13.5 12 14.5 9.5 14.5 7.5 C 14.5 5.5 13.5 4 12 4 Z M 4.5 6 L 5.5 6 L 5.5 7 L 6.5 7 L 6.5 8 L 5.5 8 L 5.5 9 L 4.5 9 L 4.5 8 L 3.5 8 L 3.5 7 L 4.5 7 Z M 11.5 6.5 A 0.8 0.8 0 1 1 11.5 8.1 A 0.8 0.8 0 1 1 11.5 6.5 Z M 10 8 A 0.8 0.8 0 1 1 10 9.6 A 0.8 0.8 0 1 1 10 8 Z",
            IconColor = "#38BDF8", IconBgColor = "#2238BDF8",
            Name = "Steam",
            Url = "https://store.steampowered.com",
            SecondaryUrl = "https://steamcommunity.com",
            EndpointDisplay = "store.steampowered.com",
            Category = "Gaming",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Магазин и сообщество Valve"
        },
        new TestTarget
        {
            Icon = "✈️",
            IconGeometry = "M 15 1 L 1 7.5 L 6.5 10 L 9 15 L 11 12.5 L 14 15 Z M 6.5 10 L 13 3.5 L 8 11.5 Z",
            IconColor = "#38BDF8", IconBgColor = "#2238BDF8",
            Name = "Telegram Web",
            Url = "https://web.telegram.org",
            EndpointDisplay = "web.telegram.org",
            Category = "Messenger",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Веб-клиент (прокси — на вкладке Telegram)"
        },
        new TestTarget
        {
            Icon = "🌐",
            IconGeometry = "M 8 1 A 7 7 0 1 0 8 15 A 7 7 0 1 0 8 1 Z M 1.5 8 H 14.5 M 8 1.5 C 10 3.5 11.2 5.6 11.2 8 C 11.2 10.4 10 12.5 8 14.5 C 6 12.5 4.8 10.4 4.8 8 C 4.8 5.6 6 3.5 8 1.5 Z",
            IconColor = "#34D399", IconBgColor = "#2234D399",
            Name = "Google",
            Url = "https://google.com/generate_204",
            SecondaryUrl = "https://www.google.com/generate_204",
            EndpointDisplay = "google.com",
            Category = "Google",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Сетевая доступность Google"
        },
        new TestTarget
        {
            Icon = "☁️",
            IconGeometry = "M 5 13 C 3.3 13 2 11.7 2 10 C 2 8.5 3.1 7.2 4.5 7 C 4.9 4.7 6.9 3 9.3 3 C 12.1 3 14.3 5.1 14.5 7.8 C 15.4 8.3 16 9.3 16 10.5 C 16 11.9 14.9 13 13.5 13 Z",
            IconColor = "#FB923C", IconBgColor = "#22FB923C",
            Name = "Cloudflare CDN",
            Url = "https://cloudflare.com",
            EndpointDisplay = "cloudflare.com",
            Category = "Cloudflare",
            Status = "Ожидание", BadgeColor = "#9B9893",
            Details = "Edge TLS-рукопожатие"
        }
    };

    public async Task<NetworkInfo> DetectNetworkInfoAsync(CancellationToken ct = default)
    {
        var info = new NetworkInfo();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3.5));
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://ipinfo.io/json");
            using var res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
            if (res.IsSuccessStatusCode)
            {
                await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
                var root = doc.RootElement;

                string ip = root.TryGetProperty("ip", out var ipProp) ? ipProp.GetString() ?? "" : "";
                string org = root.TryGetProperty("org", out var orgProp) ? orgProp.GetString() ?? "" : "";
                string city = root.TryGetProperty("city", out var cityProp) ? cityProp.GetString() ?? "" : "";
                string country = root.TryGetProperty("country", out var countryProp) ? countryProp.GetString() ?? "" : "";

                if (!string.IsNullOrEmpty(ip)) info.Ip = ip;
                if (!string.IsNullOrEmpty(org)) info.Isp = org;
                if (!string.IsNullOrEmpty(country)) info.Location = $"{city}, {country}".Trim(',', ' ');
                info.DpiStatus = "Готов к проверке доступности";
                info.BadgeColor = "#2F7BD6";
                return info;
            }
        }
        catch { }

        try
        {
            using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts2.CancelAfter(TimeSpan.FromSeconds(3.0));
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://ipwho.is/");
            using var res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts2.Token);
            if (res.IsSuccessStatusCode)
            {
                await using var stream = await res.Content.ReadAsStreamAsync(cts2.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts2.Token);
                var root = doc.RootElement;

                string ip = root.TryGetProperty("ip", out var ipProp) ? ipProp.GetString() ?? "" : "";
                string city = root.TryGetProperty("city", out var cityProp) ? cityProp.GetString() ?? "" : "";
                string country = root.TryGetProperty("country", out var countryProp) ? countryProp.GetString() ?? "" : "";
                string isp = "";
                if (root.TryGetProperty("connection", out var conn) && conn.TryGetProperty("isp", out var ispProp))
                {
                    isp = ispProp.GetString() ?? "";
                }

                if (!string.IsNullOrEmpty(ip)) info.Ip = ip;
                if (!string.IsNullOrEmpty(isp)) info.Isp = isp;
                if (!string.IsNullOrEmpty(country)) info.Location = $"{city}, {country}".Trim(',', ' ');
                info.DpiStatus = "Готов к проверке доступности";
                info.BadgeColor = "#2F7BD6";
                return info;
            }
        }
        catch { }

        try
        {
            using var cts3 = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts3.CancelAfter(TimeSpan.FromSeconds(2.0));
            var ipFallback = await _httpClient.GetStringAsync("https://api.ipify.org", cts3.Token);
            info.Ip = ipFallback.Trim();
            info.Isp = "Провайдер не определён";
            info.Location = "Регион не определён";
            info.DpiStatus = "Готов к проверке доступности";
            info.BadgeColor = "#2F7BD6";
        }
        catch
        {
            info.Ip = "Не определён";
            info.Isp = "Не определён";
            info.Location = "Сеть/DNS недоступны";
            info.DpiStatus = "Нет ответа от сети";
            info.BadgeColor = "#D64A40";
        }
        return info;
    }

    private static string ExtractRegex(string source, string pattern)
    {
        var match = Regex.Match(source, pattern);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    public async Task TestTargetAsync(TestTarget target, CancellationToken ct = default)
    {
        target.IsTesting = true;
        target.Status = "Тест...";
        target.BadgeColor = "#2F7BD6";
        target.Details = $"Подключение к {target.EndpointDisplay}...";

        try
        {
            var probe = await ProbeEndpointAsync(target.Url, TimeSpan.FromSeconds(3.5), ct);
            if (probe.Ok)
            {
                target.LatencyMs = probe.LatencyMs;
                target.Status = $"{probe.LatencyMs} мс";
                target.BadgeColor = probe.LatencyMs < 300 ? "#2F9E62" : "#D9822B";
                target.Details = probe.Info;
                return;
            }

            if (!string.IsNullOrEmpty(target.SecondaryUrl) && !ct.IsCancellationRequested)
            {
                var secProbe = await ProbeEndpointAsync(target.SecondaryUrl, TimeSpan.FromSeconds(2.5), ct);
                if (secProbe.Ok)
                {
                    target.LatencyMs = secProbe.LatencyMs;
                    target.Status = $"▲ {secProbe.LatencyMs} мс";
                    target.BadgeColor = "#D9822B";
                    target.Details = $"Основной адрес недоступен ({probe.Error}); запасной: {secProbe.Info}";
                    return;
                }
            }

            target.LatencyMs = -1;
            target.Status = probe.ShortBadge;
            target.BadgeColor = "#D64A40";
            target.Details = $"{probe.Error} • {target.EndpointDisplay}";
        }
        catch (OperationCanceledException)
        {
            target.LatencyMs = -1;
            target.Status = "Отмена";
            target.BadgeColor = "#9B9893";
            target.Details = "Тест прерван";
        }
        finally
        {
            target.IsTesting = false;
        }
    }

    public Task TestAllAsync(IEnumerable<TestTarget> targets, CancellationToken ct = default) =>
        Task.WhenAll(targets.Select(t => TestTargetAsync(t, ct)));

    private readonly record struct ProbeOutcome(bool Ok, int LatencyMs, string ShortBadge, string Info, string Error);

    private static async Task<ProbeOutcome> ProbeEndpointAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        try
        {
            if (url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0");
                await ws.ConnectAsync(new Uri(url), linked.Token);
                sw.Stop();
                ws.Abort();
                return new(true, (int)sw.ElapsedMilliseconds, "OK", "WSS 101 OK (голосовой UDP отдельно)", "");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);

            int code = (int)res.StatusCode;
            bool expect204 = url.Contains("generate_204", StringComparison.OrdinalIgnoreCase);
            bool expectBody = url.Contains("report_mapping", StringComparison.OrdinalIgnoreCase);

            if (expect204)
            {
                if (code is not (204 or 200))
                    return new(false, -1, $"✗ {code}", "", $"Ожидался HTTP 204/200, получен HTTP {code}");
            }
            else if (code is >= 300 and < 400)
            {
                if (!IsSafeSameBrandRedirect(url, res.Headers.Location, out var redirReason))
                    return new(false, -1, "✗ Редирект", "", redirReason);
            }
            else if (code is < 200 or >= 400)
            {
                return new(false, -1, $"✗ {code}", "", $"Сервер вернул HTTP {code}");
            }

            // Читаем до 4 КБ тела, чтобы проверить реальную передачу данных после заголовков
            using var stream = await res.Content.ReadAsStreamAsync(linked.Token);
            var buf = new byte[4096];
            int bytesRead = await stream.ReadAsync(buf.AsMemory(0, buf.Length), linked.Token);
            sw.Stop();

            if (expectBody && bytesRead == 0)
                return new(false, -1, "✗ Пусто", "", "Пустой ответ от узла CDN");

            return new(true, (int)sw.ElapsedMilliseconds, "OK", $"TLS + HTTP {code} OK", "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, -1, "✗ Таймаут", "", $"Таймаут соединения (>{timeout.TotalSeconds:0.#}с): возможна фильтрация, потеря пакетов или сбой узла");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (WebSocketException wex)
        {
            return new(false, -1, "✗ WSS", "", $"Ошибка WebSocket-рукопожатия: {wex.Message}");
        }
        catch (HttpRequestException ex)
        {
            string msg = ex.InnerException?.Message ?? ex.Message;
            if (msg.Contains("reset", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase) ||
                (ex.InnerException is SocketException sex && sex.SocketErrorCode == SocketError.ConnectionReset))
                return new(false, -1, "✗ RST", "", "Соединение сброшено (TCP RST): возможен сброс фильтром, антивирусом или сервером");

            if (msg.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("handshake", StringComparison.OrdinalIgnoreCase))
                return new(false, -1, "✗ TLS", "", "Ошибка TLS-рукопожатия: возможна блокировка по SNI, вмешательство прокси/АВ или сбой сертификата");

            if (msg.Contains("nodename", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("known host", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase))
                return new(false, -1, "✗ DNS", "", "Ошибка разрешения DNS");

            return new(false, -1, "✗ Ошибка", "", msg);
        }
        catch (Exception ex)
        {
            return new(false, -1, "✗ Ошибка", "", ex.Message);
        }
    }

    private static bool IsSafeSameBrandRedirect(string originalUrl, Uri? location, out string reason)
    {
        reason = string.Empty;
        if (location == null) { reason = "Редирект 3xx без заголовка Location"; return false; }
        if (!location.IsAbsoluteUri) return true;
        if (!location.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Подозрительный HTTP-редирект на {location.Host}";
            return false;
        }

        string origRoot = GetRootDomain(new Uri(originalUrl).Host);
        string destRoot = GetRootDomain(location.Host);
        if (origRoot.Equals(destRoot, StringComparison.OrdinalIgnoreCase) ||
            (origRoot == "youtube.com" && destRoot == "google.com"))
            return true;

        reason = $"Редирект на сторонний хост ({location.Host})";
        return false;
    }

    private static string GetRootDomain(string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^2]}.{parts[^1]}" : host;
    }

    public async Task<int> RunBaselineProbeAsync(CancellationToken ct)
    {
        var t = TimeSpan.FromSeconds(2.0);
        var results = await Task.WhenAll(
            ProbeEndpointAsync("wss://gateway.discord.gg/?v=10&encoding=json", t, ct),
            ProbeEndpointAsync("https://discord.com", t, ct),
            ProbeEndpointAsync("https://redirector.googlevideo.com/report_mapping", t, ct),
            ProbeEndpointAsync("https://www.youtube.com", t, ct),
            ProbeEndpointAsync("https://store.steampowered.com", t, ct),
            ProbeEndpointAsync("https://web.telegram.org", t, ct),
            ProbeEndpointAsync("https://google.com/generate_204", t, ct),
            ProbeEndpointAsync("https://cloudflare.com", t, ct));

        return results.Count(r => r.Ok);
    }

    public async Task<BenchmarkResult> QuickBenchmarkConfigAsync(
        ZapretManager manager, ZapretConfig config,
        Action<BenchmarkResult>? onStepUpdated = null, CancellationToken ct = default)
    {
        var result = new BenchmarkResult { Config = config, Status = "⏳ Проверяется...", BadgeColor = "#2F7BD6" };
        onStepUpdated?.Invoke(result);

        if (!await manager.StartAsync(config, ct))
        {
            result.Status = "0% Ошибка запуска";
            result.BadgeColor = "#D64A40";
            result.DiscordVoiceStatus = result.DiscordAppStatus = result.YouTubeStreamStatus = result.YouTubeWebStatus =
                result.SteamStatus = result.TelegramStatus = result.GoogleStatus = result.CloudflareStatus = "✗ Ошибка";
            onStepUpdated?.Invoke(result);
            return result;
        }

        await Task.Delay(950, ct);
        if (ct.IsCancellationRequested) return result;

        var timeout = TimeSpan.FromSeconds(2.2);

        async Task<(bool Ok, int Ms)> ProbePair(string url, string? secondary, Action<bool, string> apply)
        {
            var r = await ProbeEndpointAsync(url, timeout, ct);
            if (!r.Ok && secondary != null && !ct.IsCancellationRequested)
                r = await ProbeEndpointAsync(secondary, TimeSpan.FromSeconds(1.5), ct);

            apply(r.Ok, r.Ok ? $"✓ {r.LatencyMs} мс" : r.ShortBadge);
            onStepUpdated?.Invoke(result);
            return (r.Ok, r.LatencyMs);
        }

        var outcomes = await Task.WhenAll(
            ProbePair("wss://gateway.discord.gg/?v=10&encoding=json", null, (ok, s) => { result.DiscordVoiceOk = ok; result.DiscordVoiceStatus = s; }),
            ProbePair("https://discord.com", null, (ok, s) => { result.DiscordAppOk = ok; result.DiscordAppStatus = s; }),
            ProbePair("https://redirector.googlevideo.com/report_mapping", null, (ok, s) => { result.YouTubeStreamOk = ok; result.YouTubeStreamStatus = s; }),
            ProbePair("https://www.youtube.com", "https://i.ytimg.com/generate_204", (ok, s) => { result.YouTubeWebOk = ok; result.YouTubeWebStatus = s; }),
            ProbePair("https://store.steampowered.com", null, (ok, s) => { result.SteamOk = ok; result.SteamStatus = s; }),
            ProbePair("https://web.telegram.org", null, (ok, s) => { result.TelegramOk = ok; result.TelegramStatus = s; }),
            ProbePair("https://google.com/generate_204", null, (ok, s) => { result.GoogleOk = ok; result.GoogleStatus = s; }),
            ProbePair("https://cloudflare.com", null, (ok, s) => { result.CloudflareOk = ok; result.CloudflareStatus = s; })
        );

        int okCount = outcomes.Count(x => x.Ok);
        int totalMs = outcomes.Where(x => x.Ok && x.Ms > 0).Sum(x => x.Ms);

        result.SuccessPercent = (int)Math.Round((okCount / 8.0) * 100.0);
        result.AvgLatencyMs = okCount > 0 ? totalMs / okCount : -1;
        (result.Status, result.BadgeColor) = result.SuccessPercent switch
        {
            100 => ("100% Отлично", "#2F9E62"),
            >= 75 => ($"{result.SuccessPercent}% Работает", "#2F7BD6"),
            >= 50 => ($"{result.SuccessPercent}% Частично", "#D9822B"),
            > 0 => ($"{result.SuccessPercent}% Слабо", "#C8642A"),
            _ => ("0% Не работает", "#D64A40")
        };

        onStepUpdated?.Invoke(result);
        return result;
    }

    public async Task<List<TestTarget>> TestUserDomainsAsync(
        IEnumerable<string> domainLines,
        Action<TestTarget>? onDomainTested = null,
        CancellationToken ct = default)
    {
        var targets = new List<TestTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in domainLines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string raw = line.Trim();
            if (raw.StartsWith('#') || raw.StartsWith(';') || raw.Contains('/'))
                continue;

            string d = ListManager.NormalizeDomain(raw);
            if (string.IsNullOrWhiteSpace(d) || IPAddress.TryParse(d, out _))
                continue;
            if (!seen.Add(d))
                continue;

            targets.Add(new TestTarget
            {
                Icon = "🌐",
                IconGeometry = "M 12 2 A 10 10 0 1 0 12 22 A 10 10 0 1 0 12 2 Z",
                IconColor = "#38BDF8",
                IconBgColor = "#2038BDF8",
                Name = d,
                Url = $"https://{d}",
                EndpointDisplay = d,
                Category = "Пользовательский список",
                Status = "Ожидание",
                BadgeColor = "#9B9893",
                Details = "Готов к проверке"
            });
        }

        using var semaphore = new SemaphoreSlim(6, 6);
        var tasks = targets.Select(async target =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested) return;
                await TestTargetAsync(target, ct);
                onDomainTested?.Invoke(target);
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
        return targets;
    }
}
