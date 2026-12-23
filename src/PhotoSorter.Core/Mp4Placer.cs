using System.Text;

namespace PhotoSorter.Core;

public enum Mp4Status
{
    Matched,          // 이동 예정
    Estimated,        // 이동 예정. 원본 MOV 가 없어 주변 번호의 사진으로 폴더를 추정함
    Moved,            // 이동 완료
    Failed,           // 이동 중 오류
    NoSource,         // 같은 이름의 MOV 없음
    EstimateUnclear,  // 같은 이름의 MOV 가 없고 주변 번호로도 폴더를 정할 수 없음
    DurationMismatch, // 이름은 같지만 재생 길이가 다름
    Ambiguous,        // 조건에 맞는 MOV 가 2개 이상
    ReadError,        // 재생 길이를 읽지 못함
    Conflict,         // 최종 위치에 파일이 있거나 두 MP4 의 최종 위치가 같음
}

public sealed record Mp4PlaceOptions
{
    /// <summary>원본 MOV 루트. 읽기만 한다.</summary>
    public required string SourceRoot { get; init; }
    public required string ConvertedDirectory { get; init; }
    public required string OutputRoot { get; init; }
    public required string LogDirectory { get; init; }
    public double DurationTolerance { get; init; } = 0.3;
    public bool RestoreModifiedTime { get; init; } = true;

    /// <summary>같은 이름의 MOV 가 없는 MP4 를 앞뒤 번호 사진의 폴더로 추정해 옮긴다.</summary>
    public bool EstimateFromNeighbors { get; init; }
    public int NeighborRange { get; init; } = 10;
}

public sealed record Mp4Item(
    string Mp4, Mp4Status Status, double? Seconds = null, string? Mov = null, string? Target = null, string? Detail = null)
{
    /// <summary>실행하면 옮길 항목인지 여부</summary>
    public bool IsPlanned => Status is Mp4Status.Matched or Mp4Status.Estimated;
}

/// <param name="NotConverted">최종 위치에 MP4 가 없는(미리보기에서는 이동 후에도 없을) 원본 MOV</param>
public sealed record Mp4Plan(IReadOnlyList<Mp4Item> Items, IReadOnlyList<string> NotConverted);

/// <summary>변환 MP4 를 짝이 되는 원본 MOV 와 같은 상대 경로로 옮긴다. 짝은 이름과 재생 길이가 모두 맞아야 한다.</summary>
public static class Mp4Placer
{
    public const string LogSuffix = "_mp4_move.tsv";

    /// <summary>계획만 세운다. 파일, 폴더, 로그를 바꾸지 않는다.</summary>
    public static Mp4Plan BuildPlan(
        Mp4PlaceOptions options, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var sourceRoot = Path.GetFullPath(options.SourceRoot);
        var converted = Path.GetFullPath(options.ConvertedDirectory);
        var output = Path.GetFullPath(options.OutputRoot);
        if (Contains(converted, output) || Contains(output, converted))
            throw new IOException("변환 MP4 폴더와 출력 폴더는 서로 포함하지 않는 다른 폴더여야 합니다.");

        var movs = Find(sourceRoot, "*.mov");
        var index = movs.ToLookup(m => Path.GetFileNameWithoutExtension(m), StringComparer.OrdinalIgnoreCase);
        var movSeconds = new Dictionary<string, double?>();
        double? SecondsOf(string mov) =>
            movSeconds.TryGetValue(mov, out var s) ? s : movSeconds[mov] = VideoDuration.ReadSeconds(mov);

        var estimator = options.EstimateFromNeighbors
            ? new NeighborEstimator([sourceRoot, output], options.NeighborRange) : null;

        var mp4s = Find(converted, "*.mp4");
        var items = new List<Mp4Item>(mp4s.Count);
        foreach (var mp4 in mp4s)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(Match(mp4));
            progress?.Report((items.Count, mp4s.Count));
        }

        // 두 MP4 가 같은 위치로 향하면 어느 쪽도 옮기지 않는다
        var shared = items.Where(i => i.Target is not null)
            .GroupBy(i => i.Target!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Target is not { } target) continue;
            if (File.Exists(target))
                items[i] = items[i] with { Status = Mp4Status.Conflict, Detail = "최종 위치에 파일이 이미 있음" };
            else if (shared.Contains(target))
                items[i] = items[i] with { Status = Mp4Status.Conflict, Detail = "다른 MP4 와 최종 위치가 같음" };
        }

        var planned = items.Where(i => i.Status == Mp4Status.Matched)
            .Select(i => i.Target!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new Mp4Plan(items, movs.Where(m => TargetOf(m) is var t && !planned.Contains(t) && !File.Exists(t)).ToList());

        string TargetOf(string mov) =>
            Path.Combine(output, Path.ChangeExtension(Path.GetRelativePath(sourceRoot, mov), ".mp4"));

        Mp4Item Estimate(string mp4)
        {
            if (estimator is null) return new Mp4Item(mp4, Mp4Status.NoSource, Detail: "같은 이름의 MOV 없음");
            if (VideoDuration.ReadSeconds(mp4) is not { } seconds)
                return new Mp4Item(mp4, Mp4Status.ReadError, Detail: "MP4 재생 길이를 읽지 못함");
            var (folder, detail) = estimator.Estimate(mp4);
            return folder is null
                ? new Mp4Item(mp4, Mp4Status.EstimateUnclear, seconds, Detail: detail)
                : new Mp4Item(mp4, Mp4Status.Estimated, seconds, Detail: detail,
                    Target: Path.Combine(output, folder, Path.GetFileNameWithoutExtension(mp4) + ".mp4"));
        }

        Mp4Item Match(string mp4)
        {
            var named = index[Path.GetFileNameWithoutExtension(mp4)].ToList();
            if (named.Count == 0) return Estimate(mp4);

            if (VideoDuration.ReadSeconds(mp4) is not { } seconds)
                return new Mp4Item(mp4, Mp4Status.ReadError, Detail: "MP4 재생 길이를 읽지 못함");

            var hits = named.Where(m => SecondsOf(m) is { } s && Math.Abs(s - seconds) <= options.DurationTolerance).ToList();
            if (hits.Count == 1)
                return new Mp4Item(mp4, Mp4Status.Matched, seconds, hits[0], TargetOf(hits[0]));
            if (hits.Count > 1)
                return new Mp4Item(mp4, Mp4Status.Ambiguous, seconds,
                    Detail: "후보: " + string.Join(", ", hits.Select(h => Path.GetRelativePath(sourceRoot, h))));
            if (named.Any(m => SecondsOf(m) is null))
                return new Mp4Item(mp4, Mp4Status.ReadError, seconds, Detail: "원본 MOV 재생 길이를 읽지 못함");
            return new Mp4Item(mp4, Mp4Status.DurationMismatch, seconds,
                Detail: "원본 길이: " + string.Join(", ", named.Select(m => $"{SecondsOf(m):F3}초")));
        }
    }

    /// <summary>이동 예정 항목만 옮기고, 끝나면 변환본이 없는 원본을 다시 확인한다.</summary>
    public static Mp4Plan Execute(
        Mp4Plan plan, Mp4PlaceOptions options, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var items = plan.Items.ToList();
        int total = items.Count(i => i.IsPlanned), processed = 0;
        if (total > 0)
        {
            Directory.CreateDirectory(options.LogDirectory);
            var logPath = Path.Combine(options.LogDirectory, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}{LogSuffix}");
            using var log = new StreamWriter(logPath, false, new UTF8Encoding(true)) { AutoFlush = true };

            for (int i = 0; i < items.Count; i++)
            {
                if (!items[i].IsPlanned) continue;
                if (ct.IsCancellationRequested) break; // 여기까지의 기록으로 되돌릴 수 있음
                items[i] = MoveOne(items[i], options, log);
                progress?.Report((++processed, total));
            }
        }

        // 옮긴 결과를 실제 파일로 다시 확인한다
        var sourceRoot = Path.GetFullPath(options.SourceRoot);
        var output = Path.GetFullPath(options.OutputRoot);
        var missing = Find(sourceRoot, "*.mov")
            .Where(m => !File.Exists(Path.Combine(output, Path.ChangeExtension(Path.GetRelativePath(sourceRoot, m), ".mp4"))))
            .ToList();
        return new Mp4Plan(items, missing);
    }

    private static Mp4Item MoveOne(Mp4Item item, Mp4PlaceOptions options, StreamWriter log)
    {
        var target = item.Target!;
        bool moved = false;
        try
        {
            long size = new FileInfo(item.Mp4).Length;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            MoveVerified(item.Mp4, target, size);
            moved = true;
            log.WriteLine($"{item.Mp4}\t{target}");

            if (new FileInfo(target).Length != size)
                return item with { Status = Mp4Status.Failed, Detail = "옮긴 뒤 파일 크기가 다름. 최종 위치의 파일을 확인하세요." };

            // 추정한 항목은 정확한 촬영 시각을 모르므로 수정 날짜를 바꾸지 않는다
            if (options.RestoreModifiedTime && item.Mov is not null
                && MetadataReader.ReadVideoCreated(item.Mov) is { } created)
                File.SetLastWriteTimeUtc(target, created.UtcDateTime);
            return item with { Status = Mp4Status.Moved };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return item with { Status = Mp4Status.Failed, Detail = (moved ? "이동은 했지만 후처리 실패: " : "") + ex.Message };
        }
    }

    private static void MoveVerified(string source, string target, long size)
    {
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            File.Move(source, target, overwrite: false);
            return;
        }

        // 다른 드라이브: 임시 이름으로 복사 → 크기 확인 → 이름 변경 → 원본 삭제. 중단되어도 불완전한 .mp4 가 남지 않는다.
        var partial = target + ".partial";
        try
        {
            File.Copy(source, partial, overwrite: true);
            if (new FileInfo(partial).Length != size) throw new IOException("복사한 파일의 크기가 다릅니다.");
            File.Move(partial, target, overwrite: false);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
        try
        {
            File.Delete(source);
        }
        catch
        {
            File.Delete(target); // 원본을 지우지 못하면 이동 전 상태로 되돌린다
            throw;
        }
    }

    private static List<string> Find(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false, // 일부를 못 읽은 채 짝을 정하면 잘못 옮길 수 있다
        }).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool Contains(string parent, string child) =>
        (Path.TrimEndingDirectorySeparator(child) + Path.DirectorySeparatorChar).StartsWith(
            Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
