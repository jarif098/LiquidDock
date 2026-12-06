using System;
using System.Windows.Media;

namespace LiquidDock.Models;

public class MediaSessionState
{
    public bool HasSession { get; set; }
    public bool IsPlaying { get; set; }
    public string Title { get; set; } = "No Media Playing";
    public string Artist { get; set; } = "Ready";
    public string SourceApp { get; set; } = string.Empty;
    public ImageSource? AlbumArt { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; }
    public DateTime LastPositionUpdateUtc { get; set; } = DateTime.UtcNow;

    public string TrackKey => $"{Title}|{Artist}|{SourceApp}";
}
