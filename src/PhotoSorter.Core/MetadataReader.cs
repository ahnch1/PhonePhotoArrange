using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using Directory = MetadataExtractor.Directory;

namespace PhotoSorter.Core;

public static partial class MetadataReader
{
    private static readonly HashSet<string> Extensions =
        new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif", ".mov", ".mp4", ".jpg", ".jpeg", ".png" };

    /// <summary>촬영 정보가 없어 파일 수정일을 쓴 경우의 날짜 근거</summary>
    public const string FileTimeSource = "파일 수정일";

    public static bool IsVideo(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mov" or ".mp4";

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public static MediaInfo Read(string path)
    {
        IReadOnlyList<Directory> dirs;
        try { dirs = ImageMetadataReader.ReadMetadata(path); }
        catch (Exception) { dirs = []; } // 손상되었거나 형식이 다른 파일은 파일 날짜로 처리

        var ext = Path.GetExtension(path).ToLowerInvariant();
        var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
        var subIfd = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
        var qt = dirs.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault();
        var movie = dirs.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();

        var make = ifd0?.GetString(ExifDirectoryBase.TagMake)
                   ?? qt?.GetString(QuickTimeMetadataHeaderDirectory.TagMake);
        bool fromIPhone = string.Equals(make?.Trim(), "Apple", StringComparison.OrdinalIgnoreCase);

        // 규칙: 카메라 폴더는 아이폰 촬영 정보가 있는 HEIC/JPG/MOV/MP4 (HEIC 를 변환한 JPG 포함). PNG 는 항상 기타.
        bool cameraFormat = ext is ".heic" or ".heif" or ".jpg" or ".jpeg" or ".mov" or ".mp4";
        var category = cameraFormat && fromIPhone ? MediaCategory.Camera : MediaCategory.Other;

        var (takenAt, source) = ReadDate(path, subIfd, qt, movie);
        return new MediaInfo(path, category, takenAt, source, ReadLocation(dirs, qt));
    }

    /// <summary>동영상의 촬영 시각(시간대 포함). creationdate 가 없으면 헤더의 UTC 시각.</summary>
    public static DateTimeOffset? ReadVideoCreated(string path)
    {
        IReadOnlyList<Directory> dirs;
        try { dirs = ImageMetadataReader.ReadMetadata(path); }
        catch (Exception) { return null; }

        if (dirs.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault()
                ?.GetObject(QuickTimeMetadataHeaderDirectory.TagCreationDate) is DateTimeOffset created)
            return created;
        return dirs.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault() is { } movie
               && movie.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var utc) && utc.Year > 1970
            ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc))
            : null;
    }

    private static (DateTime, string) ReadDate(
        string path, ExifSubIfdDirectory? exif,
        QuickTimeMetadataHeaderDirectory? qt, QuickTimeMovieHeaderDirectory? movie)
    {
        // EXIF 촬영일시는 촬영지의 현지 시각
        if (exif is not null && exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var original)
            && original.Year > 1970)
            return (original, "EXIF");

        // 아이폰 동영상: "2026-05-01T14:22:33+0900" → 촬영지 현지 시각 그대로 사용
        // 라이브러리가 DateTimeOffset 으로 돌려준다. 문자열로 바꾸면 PC 언어 형식("오전")이 되어 해석에 실패한다.
        var created = qt?.GetObject(QuickTimeMetadataHeaderDirectory.TagCreationDate);
        if (created is DateTimeOffset offset
            || DateTimeOffset.TryParse(created?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out offset))
            return (offset.DateTime, "동영상 촬영일");

        // MOV/MP4 헤더 시각은 UTC → PC 시간대로 변환
        if (movie is not null && movie.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var utc)
            && utc.Year > 1970)
            return (DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(), "동영상 헤더");

        // 캡쳐/받은 파일처럼 촬영 정보가 없으면 파일 수정일
        return (File.GetLastWriteTime(path), FileTimeSource);
    }

    private static GeoPoint? ReadLocation(IReadOnlyList<Directory> dirs, QuickTimeMetadataHeaderDirectory? qt)
    {
        var gps = dirs.OfType<GpsDirectory>().FirstOrDefault();
        if (gps is not null && gps.TryGetGeoLocation(out var geo) && !(geo.Latitude == 0 && geo.Longitude == 0))
            return new GeoPoint(geo.Latitude, geo.Longitude);

        // MOV: ISO 6709 형식 "+37.4474+126.7316+012.000/"
        var text = qt?.GetString(QuickTimeMetadataHeaderDirectory.TagGpsLocation);
        if (text is null) return null;
        var m = Iso6709().Match(text);
        if (!m.Success) return null;
        return new GeoPoint(
            double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
            double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)")]
    private static partial Regex Iso6709();
}
