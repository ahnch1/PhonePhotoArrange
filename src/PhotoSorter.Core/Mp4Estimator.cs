namespace PhotoSorter.Core;

public sealed record Mp4EstimateOptions
{
    /// <summary>파일명을 참조할 사진·동영상이 있는 폴더. 하위 폴더 구성은 상관없다. 읽기만 한다.</summary>
    public required string ReferenceRoot { get; init; }
    public required string Mp4Directory { get; init; }
    public required string OutputRoot { get; init; }
    public required string LogDirectory { get; init; }
    public int NeighborRange { get; init; } = 10;
    public double DurationTolerance { get; init; } = 0.3;
}

/// <summary>원본 MOV 가 없는 MP4 를 주변 번호의 사진이 있는 폴더로 추정해 옮긴다.</summary>
public static class Mp4Estimator
{
    public const string LogSuffix = "_mp4_estimate_move.tsv";

    /// <summary>계획만 세운다. 파일, 폴더, 로그를 바꾸지 않는다.</summary>
    public static async Task<List<Mp4Item>> BuildPlanAsync(
        Mp4EstimateOptions options, IGeocoder? geocoder, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var reference = Path.GetFullPath(options.ReferenceRoot);
        var directory = Path.GetFullPath(options.Mp4Directory);
        var output = Path.GetFullPath(options.OutputRoot);
        Mp4Placer.RequireSeparate(directory, output);

        var estimator = new NeighborEstimator(reference, options.NeighborRange, geocoder);
        var movs = Mp4Placer.Find(reference, "*.mov")
            .ToLookup(m => Path.GetFileNameWithoutExtension(m), StringComparer.OrdinalIgnoreCase);

        var mp4s = Mp4Placer.Find(directory, "*.mp4");
        var items = new List<Mp4Item>(mp4s.Count);
        foreach (var mp4 in mp4s)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(await EstimateAsync(mp4));
            progress?.Report((items.Count, mp4s.Count));
        }
        Mp4Placer.MarkConflicts(items);
        return items;

        async Task<Mp4Item> EstimateAsync(string mp4)
        {
            if (VideoDuration.ReadSeconds(mp4) is not { } seconds)
                return new Mp4Item(mp4, Mp4Status.ReadError, Detail: "MP4 재생 길이를 읽지 못함");

            // 같은 이름의 MOV 가 있는데 길이가 다르면 번호만 같은 다른 영상이므로, 그 주변 번호도 믿을 수 없다
            var named = movs[Path.GetFileNameWithoutExtension(mp4)].ToList();
            if (named.Count > 0 && !named.Any(m => VideoDuration.ReadSeconds(m) is { } s
                                                   && Math.Abs(s - seconds) <= options.DurationTolerance))
                return new Mp4Item(mp4, Mp4Status.DurationMismatch, seconds,
                    Detail: "이름은 같지만 길이가 다른 MOV 가 있음: " + Path.GetRelativePath(reference, named[0]));

            var (folder, detail) = await estimator.EstimateAsync(mp4, ct);
            return folder is null
                ? new Mp4Item(mp4, Mp4Status.EstimateUnclear, seconds, Detail: detail)
                : new Mp4Item(mp4, Mp4Status.Estimated, seconds, Detail: detail,
                    Target: Path.Combine(output, folder, Path.GetFileNameWithoutExtension(mp4) + ".mp4"));
        }
    }

    /// <summary>추정한 항목만 옮긴다. 정확한 촬영 시각을 모르므로 수정 날짜는 바꾸지 않는다.</summary>
    public static List<Mp4Item> Execute(
        IReadOnlyList<Mp4Item> plan, Mp4EstimateOptions options,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct) =>
        Mp4Placer.MovePlanned(plan, options.LogDirectory, LogSuffix, restoreTime: false, progress, ct);
}
