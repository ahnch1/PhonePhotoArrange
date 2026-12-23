using System.Security.Cryptography;
using System.Text;

namespace PhotoSorter.Core;

public sealed record SortResult(int Done, int Duplicates, IReadOnlyList<string> Errors, string? LogPath, int Discarded = 0);

public static class SortExecutor
{
    public const string LogFolderName = "_logs";

    public static SortResult Execute(
        IReadOnlyList<PlanItem> plan, SortOptions options,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var logDir = Path.Combine(options.TargetDirectory, LogFolderName);
        Directory.CreateDirectory(logDir);
        var logPath = Path.Combine(logDir,
            $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{(options.Copy ? "copy" : "move")}.tsv");

        int done = 0, duplicates = 0, discarded = 0, processed = 0;
        var stored = new HashSet<string>(); // 저장 폴더에 있는 것이 확인된 원본
        var errors = new List<string>();
        using var log = new StreamWriter(logPath, false, new UTF8Encoding(true)) { AutoFlush = true };

        // MOV 를 버리는 항목은 짝이 되는 HEIC 를 저장한 뒤에 처리한다
        foreach (var item in plan.OrderBy(p => p.DiscardWithStill is not null))
        {
            if (ct.IsCancellationRequested) break; // 여기까지의 기록으로 되돌릴 수 있음
            var source = item.Media.Path;
            try
            {
                if (item.DiscardWithStill is { } still)
                {
                    if (!stored.Contains(still))
                        throw new IOException("짝이 되는 HEIC 를 정리하지 못해 MOV 를 그대로 두었습니다.");
                    if (!options.Copy)
                    {
                        RecycleBin.Send(source);
                        log.WriteLine($"{source}\t\t휴지통"); // 3칸 → 되돌리기 대상 아님
                    }
                    discarded++;
                    progress?.Report((++processed, plan.Count));
                    continue;
                }
                Directory.CreateDirectory(item.TargetDirectory);
                var destination = ResolveDestination(source, item.TargetDirectory);
                if (destination is null)
                {
                    duplicates++; // 동일한 파일이 이미 있음 → 원본은 그대로 둔다
                }
                else
                {
                    if (options.Copy) File.Copy(source, destination, overwrite: false);
                    else File.Move(source, destination, overwrite: false);
                    log.WriteLine($"{source}\t{destination}");
                    done++;
                }
                stored.Add(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{source}: {ex.Message}");
            }
            progress?.Report((++processed, plan.Count));
        }
        return new SortResult(done, duplicates, errors, logPath, discarded);
    }

    /// <summary>가장 최근의 "이동" 작업 기록. 복사 작업은 원본이 남아 있으므로 대상이 아니다.</summary>
    /// <remarks>MP4 추가 이동 기록(_mp4_move.tsv)도 포함된다.</remarks>
    public static string? FindLastMoveLog(string targetDirectory) =>
        FindLastLog(Path.Combine(targetDirectory, LogFolderName), "*_move.tsv");

    public static string? FindLastLog(string logDirectory, string pattern) =>
        Directory.Exists(logDirectory)
            ? Directory.EnumerateFiles(logDirectory, pattern)
                .OrderBy(Path.GetFileName, StringComparer.Ordinal).LastOrDefault()
            : null;

    public static SortResult Undo(string logPath)
    {
        int done = 0;
        var errors = new List<string>();
        foreach (var line in File.ReadAllLines(logPath, Encoding.UTF8).Reverse())
        {
            var parts = line.Split('\t');
            if (parts.Length != 2) continue;
            var (source, destination) = (parts[0], parts[1]);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                File.Move(destination, source, overwrite: false);
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{destination}: {ex.Message}");
            }
        }
        // 전부 복원한 기록은 다시 사용하지 않는다
        if (errors.Count == 0) File.Move(logPath, logPath + ".undone");
        return new SortResult(done, 0, errors, logPath);
    }

    /// <summary>같은 이름이 있으면: 내용이 같으면 null(중복), 다르면 "_1", "_2" 붙임</summary>
    private static string? ResolveDestination(string source, string directory)
    {
        var name = Path.GetFileNameWithoutExtension(source);
        var ext = Path.GetExtension(source);
        var candidate = Path.Combine(directory, name + ext);
        for (int n = 1; File.Exists(candidate); n++)
        {
            if (SameContent(source, candidate)) return null;
            candidate = Path.Combine(directory, $"{name}_{n}{ext}");
        }
        return candidate;
    }

    private static bool SameContent(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var sa = File.OpenRead(a);
        using var sb = File.OpenRead(b);
        return SHA256.HashData(sa).AsSpan().SequenceEqual(SHA256.HashData(sb));
    }
}
