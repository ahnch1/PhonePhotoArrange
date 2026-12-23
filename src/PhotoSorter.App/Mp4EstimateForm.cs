using PhotoSorter.Core;

namespace PhotoSorter.App;

/// <summary>원본 MOV 가 없는 MP4 를 주변 번호의 사진이 있는 연\월\일_지역 폴더로 옮기는 창</summary>
internal sealed class Mp4EstimateForm : Mp4FormBase
{
    private readonly string _baseDirectory;
    private readonly TextBox _reference, _mp4, _output;
    private readonly NumericUpDown _range;
    private readonly CheckBox _lookup;

    private List<Mp4Item>? _plan;
    private Mp4EstimateOptions? _planOptions;

    public Mp4EstimateForm(string baseDirectory) : this(
        baseDirectory,
        new TextBox { Dock = DockStyle.Fill }, new TextBox { Dock = DockStyle.Fill }, new TextBox { Dock = DockStyle.Fill },
        new NumericUpDown { Minimum = 1, Maximum = 100, Value = 10, Width = 60 },
        new CheckBox { Text = "지역 이름 조회 (GPS 좌표를 OpenStreetMap에 전송)", AutoSize = true, Checked = true })
    { }

    private Mp4EstimateForm(
        string baseDirectory, TextBox reference, TextBox mp4, TextBox output, NumericUpDown range, CheckBox lookup)
        : base("영상 위치 추정",
            "MP4와 번호가 가까운 사진을 참조 폴더에서 찾아 같은 날짜·지역 폴더로 옮깁니다. 폴더를 확인하고 미리보기를 누르세요.",
            "마지막 추정 이동 되돌리기",
            [("파일명 원본 참조 폴더", reference), ("MP4 폴더", mp4), ("이동 후 폴더", output)],
            [OptionLabel("찾을 번호 범위(±)"), range, lookup],
            [("파일", 180), ("판정", 130), ("길이", 80), ("이동할 위치 / 사유", 690)])
    {
        _baseDirectory = baseDirectory;
        (_reference, _mp4, _output, _range, _lookup) = (reference, mp4, output, range, lookup);

        if (string.IsNullOrWhiteSpace(baseDirectory)) return;
        _reference.Text = Path.Combine(baseDirectory, "카메라HEIC");
        _mp4.Text = Path.Combine(baseDirectory, "카메라Conv");
        _output.Text = Path.Combine(baseDirectory, "카메라");
    }

    protected override bool HasWork => _plan is { } plan && plan.Any(i => i.IsPlanned);
    protected override string UndoLogSuffix => Mp4Estimator.LogSuffix;
    protected override void DropPlan() => (_plan, _planOptions) = (null, null);

    /// <summary>저장 폴더 안으로 옮기면 메인 화면에서도 되돌릴 수 있도록 저장 폴더의 _logs 를 쓴다</summary>
    protected override string? UndoLogDirectory
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_output.Text)) return null;
            var output = Path.GetFullPath(_output.Text);
            if (!string.IsNullOrWhiteSpace(_baseDirectory))
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_baseDirectory));
                if ((output + Path.DirectorySeparatorChar).StartsWith(
                        root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(root, SortExecutor.LogFolderName);
            }
            return Path.Combine(output, SortExecutor.LogFolderName);
        }
    }

    protected override async Task PreviewAsync()
    {
        if (!Directory.Exists(_reference.Text) || !Directory.Exists(_mp4.Text) || UndoLogDirectory is not { } logs)
        {
            MessageBox.Show(this, "파일명 원본 참조 폴더와 MP4 폴더가 있는지, 이동 후 폴더를 지정했는지 확인하세요.", Text);
            return;
        }
        ClearPlan();
        var options = new Mp4EstimateOptions
        {
            ReferenceRoot = _reference.Text,
            Mp4Directory = _mp4.Text,
            OutputRoot = _output.Text,
            LogDirectory = logs,
            NeighborRange = (int)_range.Value,
        };
        bool lookup = _lookup.Checked;
        await BusyAsync(async (progress, ct) =>
        {
            using var geocoder = lookup ? new NominatimGeocoder() : null;
            var plan = await Task.Run(() => Mp4Estimator.BuildPlanAsync(options, geocoder, progress, ct), ct);
            (_plan, _planOptions) = (plan, options);
            ShowPlan(plan);
            _status.Text = "[미리보기] " + Summary(plan, Mp4Status.Estimated, "추정");
        });
    }

    protected override async Task RunAsync()
    {
        if (_plan is not { } plan || _planOptions is not { } options) return;
        int count = plan.Count(i => i.IsPlanned);
        if (!Confirm($"MP4 {count}개를 추정한 폴더로 옮길까요?\n나머지 {plan.Count - count}개는 옮기지 않습니다.")) return;

        await MoveAsync(async (progress, ct) =>
        {
            var result = await Task.Run(() => Mp4Estimator.Execute(plan, options, progress, ct));
            ShowPlan(result);
            int left = result.Count(i => i.IsPlanned);
            _status.Text = (left > 0 ? $"취소됨 (남음 {left}) - " : "") + Summary(result, Mp4Status.Moved, "이동");
        });
    }

    private void ShowPlan(List<Mp4Item> items) =>
        ShowRows(items
            .OrderBy(i => i.Status is not (Mp4Status.Estimated or Mp4Status.Moved)) // 추정 결과를 먼저 확인하도록
            .Select(i => new[] { Path.GetFileName(i.Mp4), StatusText(i.Status), Seconds(i), TargetOrReason(i) })
            .ToList());

    private static string Summary(List<Mp4Item> items, Mp4Status main, string label)
    {
        int Count(Mp4Status s) => items.Count(i => i.Status == s);
        return $"{label} {Count(main)} / 추정 불가 {Count(Mp4Status.EstimateUnclear)} / 충돌 {Count(Mp4Status.Conflict)} / "
             + $"길이 불일치 {Count(Mp4Status.DurationMismatch)} / 읽기 오류 {Count(Mp4Status.ReadError)} / 실패 {Count(Mp4Status.Failed)}";
    }
}
