using System.Text.Json.Serialization;
using System.Windows;

namespace TimeWidget.Models;

public sealed class CalendarEventInfo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public string Source { get; set; } = "Local";
    public string? ExternalId { get; set; }
    public bool IsReadOnly { get; set; }

    [JsonIgnore]
    public bool IsGoogle => Source.StartsWith("Google", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public Visibility GoogleBadgeVisibility => IsGoogle ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public Visibility EditButtonsVisibility => IsReadOnly ? Visibility.Collapsed : Visibility.Visible;
}
