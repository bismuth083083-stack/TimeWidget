using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TimeWidget.Models;

namespace TimeWidget.Services;

public sealed record GoogleSyncResult(bool Success, List<CalendarEventInfo> Events, string Message);

public static class GoogleCalendarService
{
    private const string CalendarScope = "https://www.googleapis.com/auth/calendar https://www.googleapis.com/auth/userinfo.email";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string AppDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopMiniWidgets");

    private static string SettingsPath => Path.Combine(AppDir, "google_calendar.json");
    private static string CachePath => Path.Combine(AppDir, "google_calendar_cache.json");

    public static GoogleCalendarSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new GoogleCalendarSettings();
            string json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<GoogleCalendarSettings>(json) ?? new GoogleCalendarSettings();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Google calendar settings load failed: {ex}");
            return new GoogleCalendarSettings();
        }
    }

    public static void SaveSettings(GoogleCalendarSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Google calendar settings save failed: {ex}");
        }
    }

    public static List<CalendarEventInfo> LoadCachedEvents()
    {
        try
        {
            if (!File.Exists(CachePath)) return [];
            string json = File.ReadAllText(CachePath);
            return JsonSerializer.Deserialize<List<CalendarEventInfo>>(json) ?? [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Google calendar cache load failed: {ex}");
            return [];
        }
    }

    public static void SaveCachedEvents(IEnumerable<CalendarEventInfo> events)
    {
        try
        {
            Directory.CreateDirectory(AppDir);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(events.ToList(), JsonOptions));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Google calendar cache save failed: {ex}");
        }
    }

    /// <summary>Syncs Google Calendar events using either OAuth 2.0 or a private/public .ics URL.</summary>
    public static async Task<GoogleSyncResult> SyncAsync(DateTime rangeStart, DateTime rangeEnd, CancellationToken ct = default)
    {
        GoogleCalendarSettings settings = LoadSettings();
        if (!settings.IsConfigured)
            return new GoogleSyncResult(false, LoadCachedEvents(), "尚未配置谷歌日历，请先设置 iCal 链接或登录账号。");

        try
        {
            List<CalendarEventInfo> events = string.Equals(settings.Mode, "OAuth", StringComparison.OrdinalIgnoreCase)
                ? await FetchOAuthEventsAsync(settings, rangeStart, rangeEnd, ct).ConfigureAwait(false)
                : await FetchIcsEventsAsync(settings.IcsUrl, rangeStart, rangeEnd, ct).ConfigureAwait(false);

            settings.LastSyncedAtUtc = DateTimeOffset.UtcNow;
            SaveSettings(settings);
            SaveCachedEvents(events);
            return new GoogleSyncResult(true, events, $"已同步 {events.Count} 条谷歌日程");
        }
        catch (OperationCanceledException)
        {
            return new GoogleSyncResult(false, LoadCachedEvents(), "同步已取消");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Google calendar sync failed: {ex}");
            return new GoogleSyncResult(false, LoadCachedEvents(), $"同步失败：{ex.Message}");
        }
    }

    /// <summary>Runs an interactive browser OAuth 2.0 PKCE loopback login and persists tokens.</summary>
    public static async Task<(bool Success, string Message, GoogleCalendarSettings Settings)> SignInAsync(
        string clientId, string clientSecret, string calendarId, CancellationToken ct = default)
    {
        GoogleCalendarSettings settings = LoadSettings();
        clientId = clientId.Trim();
        clientSecret = clientSecret.Trim();
        calendarId = string.IsNullOrWhiteSpace(calendarId) ? "primary" : calendarId.Trim();

        if (string.IsNullOrWhiteSpace(clientId))
            return (false, "请先填写 Google OAuth 桌面端 Client ID。", settings);

        int port = FindFreeLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/callback/";
        string verifier = GenerateRandomBase64Url(32);
        string challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = GenerateRandomBase64Url(16);

        string authUrl = "https://accounts.google.com/o/oauth2/v2/auth"
            + $"?client_id={Uri.EscapeDataString(clientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
            + "&response_type=code"
            + $"&scope={Uri.EscapeDataString(CalendarScope)}"
            + $"&code_challenge={Uri.EscapeDataString(challenge)}"
            + "&code_challenge_method=S256"
            + $"&state={Uri.EscapeDataString(state)}"
            + "&access_type=offline&prompt=consent";

        using HttpListener listener = new();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));
        using var reg = timeoutCts.Token.Register(() =>
        {
            try { listener.Stop(); } catch { }
        });

        HttpListenerContext ctx;
        try
        {
            ctx = await listener.GetContextAsync().ConfigureAwait(false);
        }
        catch (Exception) when (timeoutCts.IsCancellationRequested)
        {
            return (false, "登录超时或已取消。", settings);
        }

        string? code = ctx.Request.QueryString["code"];
        string? returnedState = ctx.Request.QueryString["state"];
        string? error = ctx.Request.QueryString["error"];

        string html = string.IsNullOrWhiteSpace(error) && !string.IsNullOrWhiteSpace(code) && returnedState == state
            ? "<!doctype html><html><meta charset='utf-8'><body style='background:#101218;color:#f5f7fa;font-family:sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><div style='text-align:center'><h2 style='color:#ff4a3d'>TimeWidget 登录成功</h2><p>可以关闭此页面并返回桌面小部件。</p></div></body></html>"
            : "<!doctype html><html><meta charset='utf-8'><body style='background:#101218;color:#f5f7fa;font-family:sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><div style='text-align:center'><h2 style='color:#ff4a3d'>授权未完成</h2><p>请返回 TimeWidget 重试。</p></div></body></html>";
        byte[] bytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
        ctx.Response.Close();
        listener.Stop();

        if (!string.IsNullOrWhiteSpace(error))
            return (false, $"Google 授权被拒绝：{error}", settings);
        if (string.IsNullOrWhiteSpace(code) || returnedState != state)
            return (false, "授权回调校验失败，请重试。", settings);

        Dictionary<string, string> form = new()
        {
            ["code"] = code,
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrWhiteSpace(clientSecret)) form["client_secret"] = clientSecret;

        using HttpResponseMessage tokenResp = await Http.PostAsync(
            "https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        string tokenBody = await tokenResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!tokenResp.IsSuccessStatusCode)
            return (false, $"换取令牌失败（HTTP {(int)tokenResp.StatusCode}）。", settings);

        using JsonDocument doc = JsonDocument.Parse(tokenBody);
        JsonElement root = doc.RootElement;
        string accessToken = root.GetProperty("access_token").GetString() ?? string.Empty;
        string refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? string.Empty : settings.RefreshToken;
        int expiresIn = root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;

        string email = await TryFetchUserEmailAsync(accessToken, ct).ConfigureAwait(false);

        settings.Mode = "OAuth";
        settings.OAuthClientId = clientId;
        settings.OAuthClientSecret = clientSecret;
        settings.CalendarId = calendarId;
        settings.AccessToken = accessToken;
        settings.RefreshToken = refreshToken;
        settings.TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 60));
        settings.AccountEmail = email;
        SaveSettings(settings);

        return (true, string.IsNullOrWhiteSpace(email) ? "登录成功！" : $"已登录：{email}", settings);
    }

    public static void SignOut()
    {
        GoogleCalendarSettings settings = LoadSettings();
        settings.AccessToken = string.Empty;
        settings.RefreshToken = string.Empty;
        settings.TokenExpiresAtUtc = null;
        settings.AccountEmail = string.Empty;
        SaveSettings(settings);
    }

    /// <summary>Updates an existing OAuth Google Calendar event.</summary>
    public static async Task<(bool Success, string Message)> UpdateGoogleEventAsync(CalendarEventInfo evt, CancellationToken ct = default)
    {
        GoogleCalendarSettings settings = LoadSettings();
        if (!string.Equals(settings.Mode, "OAuth", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(evt.ExternalId))
            return (false, "当前日程为只读，无法回写到谷歌日历。");

        string? token = await EnsureValidAccessTokenAsync(settings, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return (false, "登录已过期，请重新登录谷歌账号。");

        string calendarId = string.IsNullOrWhiteSpace(settings.CalendarId) ? "primary" : settings.CalendarId;
        string url = $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(evt.ExternalId)}";

        object payload = BuildGoogleEventPayload(evt);
        using HttpRequestMessage req = new(HttpMethod.Patch, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode
            ? (true, "已更新到谷歌日历")
            : (false, $"更新谷歌日程失败（HTTP {(int)resp.StatusCode}）");
    }

    /// <summary>Deletes an existing OAuth Google Calendar event.</summary>
    public static async Task<(bool Success, string Message)> DeleteGoogleEventAsync(CalendarEventInfo evt, CancellationToken ct = default)
    {
        GoogleCalendarSettings settings = LoadSettings();
        if (!string.Equals(settings.Mode, "OAuth", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(evt.ExternalId))
            return (false, "当前日程为只读，无法从谷歌日历删除。");

        string? token = await EnsureValidAccessTokenAsync(settings, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return (false, "登录已过期，请重新登录谷歌账号。");

        string calendarId = string.IsNullOrWhiteSpace(settings.CalendarId) ? "primary" : settings.CalendarId;
        string url = $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(evt.ExternalId)}";

        using HttpRequestMessage req = new(HttpMethod.Delete, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Gone
            ? (true, "已从谷歌日历删除")
            : (false, $"删除谷歌日程失败（HTTP {(int)resp.StatusCode}）");
    }

    private static object BuildGoogleEventPayload(CalendarEventInfo evt)
    {
        if (TimeSpan.TryParseExact(evt.TimeText, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan ts))
        {
            DateTimeOffset start = new(evt.Date.Date.Add(ts), TimeZoneInfo.Local.GetUtcOffset(evt.Date));
            DateTimeOffset end = start.AddHours(1);
            return new
            {
                summary = evt.Title,
                description = evt.Description,
                start = new { dateTime = start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture) },
                end = new { dateTime = end.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture) }
            };
        }

        string dateStr = evt.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string nextDayStr = evt.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new
        {
            summary = evt.Title,
            description = evt.Description,
            start = new { date = dateStr },
            end = new { date = nextDayStr }
        };
    }

    private static async Task<List<CalendarEventInfo>> FetchOAuthEventsAsync(
        GoogleCalendarSettings settings, DateTime rangeStart, DateTime rangeEnd, CancellationToken ct)
    {
        string? token = await EnsureValidAccessTokenAsync(settings, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Google 登录凭证已失效，请重新登录。");

        string calendarId = string.IsNullOrWhiteSpace(settings.CalendarId) ? "primary" : settings.CalendarId;
        string timeMin = new DateTimeOffset(rangeStart.Date, TimeZoneInfo.Local.GetUtcOffset(rangeStart)).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string timeMax = new DateTimeOffset(rangeEnd.Date.AddDays(1), TimeZoneInfo.Local.GetUtcOffset(rangeEnd)).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        string url = $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calendarId)}/events"
            + $"?singleEvents=true&orderBy=startTime&maxResults=250&timeMin={Uri.EscapeDataString(timeMin)}&timeMax={Uri.EscapeDataString(timeMax)}";

        using HttpRequestMessage req = new(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google API 返回 HTTP {(int)resp.StatusCode}");

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseGoogleApiEventsJson(body);
    }

    public static List<CalendarEventInfo> ParseGoogleApiEventsJson(string json)
    {
        List<CalendarEventInfo> results = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            return results;

        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.TryGetProperty("status", out var st) && string.Equals(st.GetString(), "cancelled", StringComparison.OrdinalIgnoreCase))
                continue;

            string id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            string title = item.TryGetProperty("summary", out var sumEl) ? sumEl.GetString() ?? "(无标题)" : "(无标题)";
            string desc = item.TryGetProperty("description", out var descEl) ? descEl.GetString() ?? string.Empty : string.Empty;
            string loc = item.TryGetProperty("location", out var locEl) ? locEl.GetString() ?? string.Empty : string.Empty;
            if (!string.IsNullOrWhiteSpace(loc))
                desc = string.IsNullOrWhiteSpace(desc) ? $"地点：{loc}" : $"{loc} · {desc}";

            if (!item.TryGetProperty("start", out JsonElement startEl)) continue;

            DateTime date;
            string timeText;
            if (startEl.TryGetProperty("dateTime", out var dtEl) && DateTimeOffset.TryParse(dtEl.GetString(), out DateTimeOffset dto))
            {
                DateTime local = dto.ToLocalTime().DateTime;
                date = local.Date;
                timeText = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            else if (startEl.TryGetProperty("date", out var dEl) && DateTime.TryParseExact(dEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
            {
                date = d.Date;
                timeText = "全天";
            }
            else continue;

            results.Add(new CalendarEventInfo
            {
                Date = date,
                Title = title.Trim(),
                TimeText = timeText,
                Description = desc.Replace("\r", " ").Replace("\n", " ").Trim(),
                Source = "GoogleOAuth",
                ExternalId = id,
                IsReadOnly = false
            });
        }

        return results;
    }

    private static async Task<List<CalendarEventInfo>> FetchIcsEventsAsync(
        string icsUrl, DateTime rangeStart, DateTime rangeEnd, CancellationToken ct)
    {
        if (!Uri.TryCreate(icsUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("iCal 链接格式无效，需要以 http:// 或 https:// 开头。");

        using HttpRequestMessage req = new(HttpMethod.Get, uri);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 TimeWidget/1.5");
        using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        string content = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseIcs(content, rangeStart, rangeEnd);
    }

    /// <summary>Parses RFC 5545 iCalendar (.ics) VEVENT blocks into CalendarEventInfo items.</summary>
    public static List<CalendarEventInfo> ParseIcs(string icsContent, DateTime rangeStart, DateTime rangeEnd)
    {
        List<CalendarEventInfo> results = [];
        if (string.IsNullOrWhiteSpace(icsContent)) return results;

        // Unfold RFC 5545 folded lines (CRLF/LF followed by space or tab).
        string normalized = icsContent.Replace("\r\n", "\n").Replace("\r", "\n");
        List<string> lines = [];
        foreach (string raw in normalized.Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && lines.Count > 0)
                lines[^1] += raw[1..];
            else
                lines.Add(raw);
        }

        bool inEvent = false;
        string? uid = null, summary = null, description = null, location = null;
        string? dtStartRaw = null, dtStartParams = null;

        foreach (string line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true;
                uid = summary = description = location = dtStartRaw = dtStartParams = null;
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && !string.IsNullOrWhiteSpace(dtStartRaw)
                    && TryParseIcsDateTime(dtStartRaw, dtStartParams, out DateTime date, out string timeText)
                    && date >= rangeStart.Date && date <= rangeEnd.Date)
                {
                    string desc = UnescapeIcsText(description ?? string.Empty);
                    string loc = UnescapeIcsText(location ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(loc))
                        desc = string.IsNullOrWhiteSpace(desc) ? $"地点：{loc}" : $"{loc} · {desc}";

                    results.Add(new CalendarEventInfo
                    {
                        Date = date,
                        Title = string.IsNullOrWhiteSpace(summary) ? "(无标题)" : UnescapeIcsText(summary),
                        TimeText = timeText,
                        Description = desc.Replace("\n", " ").Trim(),
                        Source = "GoogleIcs",
                        ExternalId = uid,
                        IsReadOnly = true
                    });
                }

                inEvent = false;
                continue;
            }

            if (!inEvent) continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;

            string left = line[..colon];
            string value = line[(colon + 1)..];
            int semi = left.IndexOf(';');
            string key = (semi > 0 ? left[..semi] : left).ToUpperInvariant();
            string param = semi > 0 ? left[(semi + 1)..] : string.Empty;

            switch (key)
            {
                case "UID": uid = value.Trim(); break;
                case "SUMMARY": summary = value.Trim(); break;
                case "DESCRIPTION": description = value.Trim(); break;
                case "LOCATION": location = value.Trim(); break;
                case "DTSTART":
                    dtStartRaw = value.Trim();
                    dtStartParams = param;
                    break;
            }
        }

        return results;
    }

    private static bool TryParseIcsDateTime(string raw, string? param, out DateTime date, out string timeText)
    {
        date = default;
        timeText = "全天";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        if ((param is not null && param.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase)) || raw.Length == 8)
        {
            if (DateTime.TryParseExact(raw[..Math.Min(8, raw.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
            {
                date = d.Date;
                timeText = "全天";
                return true;
            }
            return false;
        }

        if (raw.EndsWith('Z') && DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime utc))
        {
            DateTime local = utc.ToLocalTime();
            date = local.Date;
            timeText = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            return true;
        }

        if (DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime localDt))
        {
            date = localDt.Date;
            timeText = localDt.ToString("HH:mm", CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static string UnescapeIcsText(string text)
    {
        return text
            .Replace("\\n", "\n")
            .Replace("\\N", "\n")
            .Replace("\\,", ",")
            .Replace("\\;", ";")
            .Replace("\\\\", "\\")
            .Trim();
    }

    private static async Task<string?> EnsureValidAccessTokenAsync(GoogleCalendarSettings settings, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(settings.AccessToken)
            && settings.TokenExpiresAtUtc.HasValue
            && settings.TokenExpiresAtUtc.Value > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            return settings.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(settings.RefreshToken) || string.IsNullOrWhiteSpace(settings.OAuthClientId))
            return string.IsNullOrWhiteSpace(settings.AccessToken) ? null : settings.AccessToken;

        Dictionary<string, string> form = new()
        {
            ["client_id"] = settings.OAuthClientId,
            ["refresh_token"] = settings.RefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(settings.OAuthClientSecret)) form["client_secret"] = settings.OAuthClientSecret;

        using HttpResponseMessage resp = await Http.PostAsync(
            "https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(body);
        string accessToken = doc.RootElement.GetProperty("access_token").GetString() ?? string.Empty;
        int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        settings.AccessToken = accessToken;
        settings.TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 60));
        SaveSettings(settings);
        return accessToken;
    }

    private static async Task<string> TryFetchUserEmailAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return string.Empty;
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("email", out var em) ? em.GetString() ?? string.Empty : string.Empty;
        }
        catch { return string.Empty; }
    }

    private static int FindFreeLoopbackPort()
    {
        using TcpListener tcp = new(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static string GenerateRandomBase64Url(int byteCount) =>
        Base64UrlEncode(RandomNumberGenerator.GetBytes(byteCount));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
