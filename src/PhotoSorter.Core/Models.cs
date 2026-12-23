namespace PhotoSorter.Core;

public enum MediaCategory
{
    Camera,   // 아이폰 촬영 정보가 있는 HEIC / JPG / MOV / MP4
    Other     // 캡쳐, PNG, 아이폰 촬영 정보가 없는 HEIC / JPG / MOV / MP4
}

public sealed record GeoPoint(double Latitude, double Longitude);

public sealed record MediaInfo(
    string Path,
    MediaCategory Category,
    DateTime TakenAt,
    string DateSource,
    GeoPoint? Location);

/// <summary>미리보기 한 줄 = 파일 하나의 이동 계획</summary>
/// <param name="DiscardWithStill">값이 있으면 정리할 라이브 포토 MOV. 짝이 되는 HEIC 의 원본 경로.</param>
public sealed record PlanItem(MediaInfo Media, string? Region, string TargetDirectory, string? DiscardWithStill = null);

public sealed record SortOptions
{
    public required string SourceDirectory { get; init; }
    public required string TargetDirectory { get; init; }
    public bool IncludeSubdirectories { get; init; } = true;
    public bool Copy { get; init; }

    /// <summary>라이브 포토의 MOV 를 휴지통으로 보낸다. 복사 모드에서는 원본을 두고 복사만 하지 않는다.</summary>
    public bool DiscardLivePhotoMov { get; init; }
    public string CameraFolderName { get; init; } = "카메라";
    public string OtherFolderName { get; init; } = "기타";
}
