namespace QuietTube.Playback;

public sealed record VideoTrack(int Id, int Height, int Width, string Codec, string Title)
{
    public string QualityLabel => Height > 0 ? $"{Height}p" : Title;
}
