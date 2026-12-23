namespace PhotoSorter.Core;

public enum MediaCategory
{
    Camera,   // 아이폰으로 직접 찍은 HEIC / MOV
    Other     // 캡쳐, JPG, PNG, 그 외 경로로 받은 HEIC / MOV
}

public sealed record GeoPoint(double Latitude, double Longitude);

public sealed record MediaInfo(
    string Path,
    MediaCategory Category,
    DateTime TakenAt,
    string DateSource,
    GeoPoint? Location);

/// <summary>미리보기 한 줄 = 파일 하나의 이동 계획</summary>
public sealed record PlanItem(MediaInfo Media, string? Region, string TargetDirectory);

public sealed record SortOptions
{
    public required string SourceDirectory { get; init; }
    public required string TargetDirectory { get; init; }
    public bool Copy { get; init; }
    public string CameraFolderName { get; init; } = "카메라";
    public string OtherFolderName { get; init; } = "기타";
}
