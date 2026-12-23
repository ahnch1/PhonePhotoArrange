using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoSorter.Core;

/// <summary>
/// IMG_3727 처럼 번호만 있는 파일이 속할 연\월\일_지역 폴더를 앞뒤 번호의 사진·원본 동영상으로 추정한다.
/// iPhone 은 번호를 다시 쓰므로, 앞뒤가 같은 폴더를 가리키고 다른 시기의 같은 번호대가 없을 때만 답한다.
/// </summary>
public sealed partial class NeighborEstimator
{
    private const int MaxDaysApart = 60; // 번호는 가까운데 날짜가 이보다 멀면 번호가 재사용된 것으로 본다

    private sealed record Neighbor(int Number, string Name, string Folder, DateTime Date);

    private readonly ILookup<int, Neighbor> _byNumber;
    private readonly int _range;

    /// <param name="root">연\월\일_지역 폴더가 바로 아래에 있는 참조 폴더</param>
    /// <param name="range">앞뒤로 찾아볼 번호 범위</param>
    public NeighborEstimator(string root, int range)
    {
        _range = range;
        _byNumber = Read(Path.GetFullPath(root)).ToLookup(n => n.Number);
        if (_byNumber.Count == 0)
            throw new IOException("참조 폴더에서 연\\월\\일_지역 폴더에 든 IMG_번호 사진을 찾지 못했습니다.\n연도 폴더(2026 등)가 바로 아래에 있는 폴더를 선택하세요.");
    }

    /// <returns>Folder: 루트 기준 상대 폴더. 추정할 수 없으면 null. Detail: 근거 또는 추정할 수 없는 이유.</returns>
    public (string? Folder, string Detail) Estimate(string path)
    {
        if (NumberOf(path) is not { } number) return (null, "IMG_번호 형식이 아니라 추정할 수 없음");

        var around = Enumerable.Range(number - _range, 2 * _range + 1).SelectMany(n => _byNumber[n]).ToList();
        // 같은 번호의 사진(라이브 포토)은 앞뒤 양쪽의 근거가 된다
        var below = Nearest(around.Where(n => n.Number <= number), number);
        var above = Nearest(around.Where(n => n.Number >= number), number);
        if (below.Count == 0 || above.Count == 0)
            return (null, around.Count == 0
                ? $"앞뒤 {_range}번 안에 사진이 없음"
                : $"{(below.Count == 0 ? "앞" : "뒤")} 번호의 사진이 없음. 가까운 사진: {Describe(below.Concat(above))}");

        var evidence = below.Concat(above).Distinct().ToList();
        var folder = evidence[0].Folder;
        if (evidence.Any(n => !n.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return (null, "앞뒤 사진의 폴더가 다름: " + Describe(evidence));

        // 번호 순서와 날짜 순서가 어긋나거나 시기가 너무 다르면 번호가 재사용된 것
        var date = evidence[0].Date;
        var reused = around.Where(n => Math.Abs((n.Date - date).TotalDays) > MaxDaysApart
                                       || (n.Date < date && n.Number >= number)
                                       || (n.Date > date && n.Number <= number)).ToList();
        if (reused.Count > 0)
            return (null, "다른 시기에 같은 번호대의 사진이 있음: " + Describe([evidence[0], reused[0]]));

        return (folder, "주변 번호로 추정 (" + string.Join(", ", evidence.Select(n => n.Name).Distinct()) + ")");
    }

    private static List<Neighbor> Nearest(IEnumerable<Neighbor> candidates, int number) =>
        candidates.GroupBy(n => Math.Abs(n.Number - number)).MinBy(g => g.Key)?.ToList() ?? [];

    private static string Describe(IEnumerable<Neighbor> neighbors) =>
        string.Join(", ", neighbors.DistinctBy(n => (n.Number, n.Folder)).Select(n => $"{n.Name} → {n.Folder}"));

    private static IEnumerable<Neighbor> Read(string root)
    {
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(root, "IMG_*", walk))
        {
            // MP4 는 추정으로 옮긴 파일일 수 있어 근거로 쓰지 않는다
            if (Path.GetExtension(file).ToLowerInvariant() is not (".heic" or ".heif" or ".jpg" or ".jpeg" or ".mov")) continue;
            if (NumberOf(file) is not { } number) continue;

            var folder = Path.GetRelativePath(root, Path.GetDirectoryName(file)!);
            var match = DateFolder().Match(folder);
            if (match.Success && DateTime.TryParseExact(
                    match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value,
                    "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                yield return new Neighbor(number, Path.GetFileName(file), folder, date);
        }
    }

    private static int? NumberOf(string path)
    {
        var match = ImageNumber().Match(Path.GetFileNameWithoutExtension(path));
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"^IMG_([0-9]{4,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageNumber();

    [GeneratedRegex(@"^([0-9]{4})\\([0-9]{2})\\([0-9]{2})_[^\\]+$")]
    private static partial Regex DateFolder();
}
