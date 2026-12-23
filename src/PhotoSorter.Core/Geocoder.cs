using System.Globalization;
using System.Text.Json;

namespace PhotoSorter.Core;

public interface IGeocoder
{
    /// <summary>지역 폴더 이름. 조회 실패 시 null.</summary>
    Task<string?> GetRegionAsync(GeoPoint point, CancellationToken ct);
}

/// <summary>
/// OpenStreetMap Nominatim 역지오코딩. 이용 정책(초당 1회 이하, 결과 캐시, 식별 가능한 User-Agent)을 지킨다.
/// </summary>
public sealed class NominatimGeocoder : IGeocoder, IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _cachePath;
    private readonly Dictionary<string, string> _cache;
    private DateTime _lastRequest = DateTime.MinValue;

    public NominatimGeocoder(string? cachePath = null)
    {
        _cachePath = cachePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PhotoSorter", "geocache.json");
        _cache = Load(_cachePath);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PhotoSorter/1.0 (personal photo organizer)");
    }

    public async Task<string?> GetRegionAsync(GeoPoint point, CancellationToken ct)
    {
        // 소수 2자리(약 1km) 단위로 캐시 → 같은 장소 사진은 한 번만 조회
        var key = string.Create(CultureInfo.InvariantCulture, $"{point.Latitude:F2},{point.Longitude:F2}");
        if (_cache.TryGetValue(key, out var cached)) return cached;

        var wait = TimeSpan.FromSeconds(1.1) - (DateTime.UtcNow - _lastRequest);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        _lastRequest = DateTime.UtcNow;

        var url = string.Create(CultureInfo.InvariantCulture,
            $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=14&accept-language=ko&lat={point.Latitude:F5}&lon={point.Longitude:F5}");
        try
        {
            var region = ParseRegion(await _http.GetStringAsync(url, ct));
            if (region is null) return null;
            _cache[key] = region;
            Save();
            return region;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return null; // 실패는 캐시하지 않고 다음에 다시 시도
        }
    }

    /// <summary>국내: "인천광역시_남동구", "경기도_성남시_분당구" / 해외: "일본_교토부_교토시"</summary>
    public static string? ParseRegion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("address", out var address)) return null;

        string? First(params string[] names)
        {
            foreach (var n in names)
                if (address.TryGetProperty(n, out var v) && v.GetString() is { Length: > 0 } s)
                    return s;
            return null;
        }

        var parts = new List<string?>();
        if (First("country_code") is { } code && code != "kr") parts.Add(First("country"));
        parts.Add(First("province", "state", "region"));
        parts.Add(First("city", "county", "town", "village"));
        var district = First("borough", "city_district", "district", "suburb");
        if (district is not null && (district.EndsWith('구') || district.EndsWith('군'))) parts.Add(district);

        var name = string.Join("_", parts.Where(p => p is not null).Distinct());
        return name.Length > 0 ? SanitizeFolderName(name) : null;
    }

    public static string SanitizeFolderName(string name)
    {
        // Windows 금지 문자 (실행 OS와 무관하게 동일 규칙)
        var chars = name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray();
        return new string(chars).Trim().TrimEnd('.');
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return [];
    }

    private void Save()
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
        File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache));
    }

    public void Dispose() => _http.Dispose();
}
