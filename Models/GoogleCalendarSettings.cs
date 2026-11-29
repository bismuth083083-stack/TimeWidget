namespace TimeWidget.Models;

public sealed class GoogleCalendarSettings
{
    /// <summary>"Ics" (read-only private iCal URL) or "OAuth" (Google OAuth 2.0 read/write).</summary>
    public string Mode { get; set; } = "Ics";
    public string IcsUrl { get; set; } = string.Empty;
    public string OAuthClientId { get; set; } = string.Empty;
    public string OAuthClientSecret { get; set; } = string.Empty;
    public string CalendarId { get; set; } = "primary";
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public DateTimeOffset? TokenExpiresAtUtc { get; set; }
    public string AccountEmail { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncedAtUtc { get; set; }

    public bool IsConfigured =>
        string.Equals(Mode, "OAuth", StringComparison.OrdinalIgnoreCase)
            ? !string.IsNullOrWhiteSpace(RefreshToken) || !string.IsNullOrWhiteSpace(AccessToken)
            : !string.IsNullOrWhiteSpace(IcsUrl);
}
