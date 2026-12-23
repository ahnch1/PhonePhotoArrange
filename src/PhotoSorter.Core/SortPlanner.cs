using System.Globalization;

namespace PhotoSorter.Core;

public sealed class SortPlanner(IGeocoder? geocoder)
{
    public const string NoLocation = "위치없음";
    public const string LookupFailed = "위치확인실패";

    public async Task<List<PlanItem>> BuildAsync(
        SortOptions options, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var source = Path.GetFullPath(options.SourceDirectory);
        var target = Path.GetFullPath(options.TargetDirectory);

        // 이미 정리된 폴더는 다시 읽지 않는다
        string[] skip =
        [
            Path.Combine(target, options.CameraFolderName) + Path.DirectorySeparatorChar,
            Path.Combine(target, options.OtherFolderName) + Path.DirectorySeparatorChar,
        ];

        var walk = new EnumerationOptions { RecurseSubdirectories = options.IncludeSubdirectories, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(source, "*", walk)
            .Where(MetadataReader.IsSupported)
            .Where(f => !skip.Any(s => f.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var media = new List<MediaInfo>(files.Count);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            media.Add(MetadataReader.Read(file));
            progress?.Report((media.Count, files.Count));
        }

        var stillOf = PairLivePhotos(media);

        var plan = new List<PlanItem>(media.Count);
        foreach (var m in media)
        {
            ct.ThrowIfCancellationRequested();
            var year = m.TakenAt.ToString("yyyy", CultureInfo.InvariantCulture);
            var month = m.TakenAt.ToString("MM", CultureInfo.InvariantCulture);
            var day = m.TakenAt.ToString("dd", CultureInfo.InvariantCulture);
            string? region = null;
            string directory;
            if (m.Category == MediaCategory.Camera)
            {
                region = m.Location is null ? NoLocation
                    : geocoder is null ? Coordinates(m.Location)
                    : await geocoder.GetRegionAsync(m.Location, ct) ?? LookupFailed;
                directory = Path.Combine(target, options.CameraFolderName, year, month, $"{day}_{region}");
            }
            else
            {
                directory = Path.Combine(target, options.OtherFolderName, year, month, day);
            }
            plan.Add(new PlanItem(m, region, directory,
                options.DiscardLivePhotoMov ? stillOf.GetValueOrDefault(m.Path) : null));
            progress?.Report((plan.Count, media.Count));
        }
        return plan;
    }

    /// <summary>라이브 포토(같은 폴더의 같은 이름 HEIC/JPG + MOV/MP4)는 사진 기준으로 함께 이동</summary>
    /// <returns>MOV 경로 → 짝이 되는 HEIC 경로 (삭제 대상만. MP4 와 JPG 만 있는 MOV 는 제외)</returns>
    private static Dictionary<string, string> PairLivePhotos(List<MediaInfo> media)
    {
        static string Key(MediaInfo m) =>
            Path.Combine(Path.GetDirectoryName(m.Path)!, Path.GetFileNameWithoutExtension(m.Path));

        var stills = media
            .Where(m => m.Category == MediaCategory.Camera
                        && !MetadataReader.IsVideo(m.Path))
            .GroupBy(Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var stillOf = new Dictionary<string, string>();
        for (int i = 0; i < media.Count; i++)
        {
            var m = media[i];
            if (!MetadataReader.IsVideo(m.Path)) continue;
            if (!stills.TryGetValue(Key(m), out var still)) continue;

            // 이름만 같은 다른 영상(카메라 번호 재사용)은 묶지 않는다
            if ((m.TakenAt - still.TakenAt).Duration() > TimeSpan.FromDays(1)) continue;

            if (Path.GetExtension(m.Path).Equals(".mov", StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(still.Path).StartsWith(".hei", StringComparison.OrdinalIgnoreCase))
                stillOf[m.Path] = still.Path;
            media[i] = m with
            {
                Category = MediaCategory.Camera,
                TakenAt = still.TakenAt,
                DateSource = "라이브 포토",
                Location = still.Location ?? m.Location,
            };
        }
        return stillOf;
    }

    internal static string Coordinates(GeoPoint p) =>
        string.Create(CultureInfo.InvariantCulture, $"좌표_{p.Latitude:F2}_{p.Longitude:F2}");
}
