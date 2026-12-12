namespace Anthology.Contracts;

/// <summary>Separates homepage recordings from live streams without changing the signed catalog schema.</summary>
public static class HomeVideoCatalog
{
    public const string IdPrefix = "home-video-";
    public const int MaximumVideos = 5;

    public static IReadOnlyList<LiveStream> ForHome(IEnumerable<LiveStream>? entries) =>
        (entries ?? []).Where(IsHomeVideo).OrderBy(video => video.Order).Take(MaximumVideos).ToArray();

    public static IEnumerable<LiveStream> ForStreams(IEnumerable<LiveStream>? entries) =>
        (entries ?? []).Where(video => !IsHomeVideo(video)).OrderBy(video => video.Order);

    private static bool IsHomeVideo(LiveStream video) => video.Id.StartsWith(IdPrefix, StringComparison.Ordinal);
}
