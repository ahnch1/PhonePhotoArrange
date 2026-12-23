using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoSorter.Core;

/// <summary>
/// IMG_3727 처럼 번호만 있는 파일이 속할 연\월\일_지역 폴더를 앞뒤 번호의 사진·원본 동영상으로 추정한다.
/// 사진이 연\월\일_지역 폴더에 있으면 그 이름을 쓰고, 다른 구성이면 사진의 촬영일과 GPS 로 이름을 만든다.
/// iPhone 은 번호를 다시 쓰므로, 앞뒤가 같은 날짜·지역이고 다른 시기의 같은 번호대가 없을 때만 답한다.
/// </summary>
public sealed partial class NeighborEstimator
{
    private const int MaxDaysApart = 60; // 번호는 가까운데 날짜가 이보다 멀면 번호가 재사용된 것으로 본다

    /// <param name="Region">폴더명에서 얻은 지역. null 이면 Location 으로 정한다.</param>
    private sealed record Neighbor(int Number, string Name, DateTime Date, string? Region, GeoPoint? Location);

    private readonly ILookup<int, string> _files;
    private readonly Dictionary<string, Neighbor?> _read = [];
    private readonly IGeocoder? _geocoder;
    private readonly int _range;

    /// <param name="root">참조 폴더. 하위 폴더의 구성은 상관없다.</param>
    /// <param name="range">앞뒤로 찾아볼 번호 범위</param>
    /// <param name="geocoder">GPS 를 지역 이름으로 바꿀 때 사용. null 이면 좌표를 폴더명에 쓴다.</param>
    public NeighborEstimator(string root, int range, IGeocoder? geocoder)
    {
        _range = range;
        _geocoder = geocoder;
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false };
        // MP4 는 추정으로 옮긴 파일일 수 있어 근거로 쓰지 않는다
        _files = Directory.EnumerateFiles(Path.GetFullPath(root), "IMG_*", walk)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".heic" or ".heif" or ".jpg" or ".jpeg" or ".mov")
            .Where(f => NumberOf(f) is not null)
            .ToLookup(f => NumberOf(f)!.Value);
        if (_files.Count == 0)
            throw new IOException("참조 폴더와 그 하위 폴더에서 IMG_번호 형식의 HEIC, JPG, MOV 를 찾지 못했습니다.");
    }

    /// <returns>Folder: 연\월\일_지역. 추정할 수 없으면 null. Detail: 근거 또는 추정할 수 없는 이유.</returns>
    public async Task<(string? Folder, string Detail)> EstimateAsync(string path, CancellationToken ct)
    {
        if (NumberOf(path) is not { } number) return (null, "IMG_번호 형식이 아니라 추정할 수 없음");

        var files = Enumerable.Range(number - _range, 2 * _range + 1).SelectMany(n => _files[n]).ToList();
        if (files.Count == 0) return (null, $"앞뒤 {_range}번 안에 사진이 없음");
        var around = files.Select(Read).OfType<Neighbor>().ToList();
        if (around.Count == 0) return (null, $"앞뒤 {_range}번 안의 사진에 촬영일 정보가 없음");

        // 같은 번호의 사진(라이브 포토)은 앞뒤 양쪽의 근거가 된다
        var below = Nearest(around.Where(n => n.Number <= number), number);
        var above = Nearest(around.Where(n => n.Number >= number), number);
        if (below.Count == 0 || above.Count == 0)
            return (null, $"{(below.Count == 0 ? "앞" : "뒤")} 번호의 사진이 없음. 가까운 사진: {Describe(below.Concat(above))}");

        var evidence = below.Concat(above).Distinct().ToList();
        var date = evidence[0].Date;
        if (evidence.Any(n => n.Date != date))
            return (null, "앞뒤 사진의 날짜가 다름: " + Describe(evidence));

        // 번호 순서와 날짜 순서가 어긋나거나 시기가 너무 다르면 번호가 재사용된 것
        var reused = around.FirstOrDefault(n => Math.Abs((n.Date - date).TotalDays) > MaxDaysApart
                                                || (n.Date < date && n.Number >= number)
                                                || (n.Date > date && n.Number <= number));
        if (reused is not null)
            return (null, "다른 시기에 같은 번호대의 사진이 있음: " + Describe([evidence[0], reused]));

        // 위치 정보가 없는 사진은 지역이 다르다는 근거가 되지 않으므로 비교에서 뺀다
        var regions = new Dictionary<string, Neighbor>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in evidence)
        {
            var region = n.Region ?? (n.Location is null ? SortPlanner.NoLocation
                : _geocoder is null ? SortPlanner.Coordinates(n.Location)
                : await _geocoder.GetRegionAsync(n.Location, ct) ?? SortPlanner.LookupFailed);
            if (region == SortPlanner.LookupFailed)
                return (null, $"{n.Name} 의 지역 이름을 확인하지 못함. 인터넷 연결을 확인하고 미리보기를 다시 누르세요.");
            if (region != SortPlanner.NoLocation) regions.TryAdd(region, n);
        }
        if (regions.Count > 1)
            return (null, "앞뒤 사진의 지역이 다름: " + string.Join(", ", regions.Select(r => $"{r.Value.Name} → {r.Key}")));

        var place = regions.Keys.FirstOrDefault() ?? SortPlanner.NoLocation;
        var folder = Path.Combine(
            date.ToString("yyyy", CultureInfo.InvariantCulture),
            date.ToString("MM", CultureInfo.InvariantCulture),
            $"{date.ToString("dd", CultureInfo.InvariantCulture)}_{place}");
        return (folder, "주변 번호로 추정 (" + string.Join(", ", evidence.Select(n => n.Name).Distinct()) + ")");
    }

    private static List<Neighbor> Nearest(IEnumerable<Neighbor> candidates, int number) =>
        candidates.GroupBy(n => Math.Abs(n.Number - number)).MinBy(g => g.Key)?.ToList() ?? [];

    private static string Describe(IEnumerable<Neighbor> neighbors) =>
        string.Join(", ", neighbors.DistinctBy(n => (n.Number, n.Date, n.Region)).Select(n =>
            $"{n.Name} → {n.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{(n.Region is null ? "" : " " + n.Region)}"));

    /// <summary>필요한 번호의 파일만 읽는다. 촬영일을 알 수 없으면 null.</summary>
    private Neighbor? Read(string file)
    {
        if (_read.TryGetValue(file, out var known)) return known;
        return _read[file] = Load();

        Neighbor? Load()
        {
            int number = NumberOf(file)!.Value;
            var name = Path.GetFileName(file);
            var match = DateFolder().Match(Path.GetDirectoryName(file)!);
            if (match.Success && DateTime.TryParseExact(
                    match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value,
                    "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return new Neighbor(number, name, date, match.Groups[4].Value, null);

            // 파일 수정일은 복사나 변환으로 바뀌므로 근거로 쓰지 않는다
            var media = MetadataReader.Read(file);
            return media.DateSource == MetadataReader.FileTimeSource ? null
                : new Neighbor(number, name, media.TakenAt.Date, null, media.Location);
        }
    }

    private static int? NumberOf(string path)
    {
        var match = ImageNumber().Match(Path.GetFileNameWithoutExtension(path));
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"^IMG_([0-9]{4,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageNumber();

    [GeneratedRegex(@"\\([0-9]{4})\\([0-9]{2})\\([0-9]{2})_([^\\]+)$")]
    private static partial Regex DateFolder();
}
