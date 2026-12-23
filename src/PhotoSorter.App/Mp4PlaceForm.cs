using PhotoSorter.Core;

namespace PhotoSorter.App;

/// <summary>변환 MP4 를 원본 MOV 와 같은 연\월\일_지역 폴더로 옮기는 창</summary>
internal sealed class Mp4PlaceForm : Mp4FormBase
{
    private readonly TextBox _source, _converted, _output, _logs;
    private readonly CheckBox _restoreTime;
    private readonly NumericUpDown _tolerance;

    private Mp4Plan? _plan;
    private Mp4PlaceOptions? _planOptions;

    public Mp4PlaceForm(string baseDirectory) : this(
        baseDirectory,
        new TextBox { Dock = DockStyle.Fill }, new TextBox { Dock = DockStyle.Fill },
        new TextBox { Dock = DockStyle.Fill }, new TextBox { Dock = DockStyle.Fill },
        new CheckBox { Text = "수정 날짜를 촬영 시각으로 복원", AutoSize = true, Checked = true },
        new NumericUpDown { DecimalPlaces = 1, Increment = 0.1m, Maximum = 5, Value = 0.3m, Width = 60 })
    { }

    private Mp4PlaceForm(
        string baseDirectory, TextBox source, TextBox converted, TextBox output, TextBox logs,
        CheckBox restoreTime, NumericUpDown tolerance)
        : base("변환 MP4 추가 이동",
            "폴더를 확인하고 미리보기를 누르세요. 원본 MOV는 옮기거나 바꾸지 않습니다.",
            "마지막 MP4 이동 되돌리기",
            [("원본 MOV 폴더", source), ("변환 MP4 폴더", converted), ("출력 폴더", output), ("로그 폴더", logs)],
            [restoreTime, OptionLabel("길이 허용 오차(초)"), tolerance],
            [("파일", 180), ("판정", 130), ("길이", 80), ("원본 MOV", 270), ("이동할 위치 / 사유", 420)])
    {
        (_source, _converted, _output, _logs) = (source, converted, output, logs);
        (_restoreTime, _tolerance) = (restoreTime, tolerance);

        if (string.IsNullOrWhiteSpace(baseDirectory)) return;
        _source.Text = Path.Combine(baseDirectory, "카메라HEIC");
        _converted.Text = Path.Combine(baseDirectory, "카메라Conv");
        _output.Text = Path.Combine(baseDirectory, "카메라");
        _logs.Text = Path.Combine(baseDirectory, SortExecutor.LogFolderName);
    }

    protected override bool HasWork => _plan is { } plan && plan.Items.Any(i => i.IsPlanned);
    protected override string? UndoLogDirectory => string.IsNullOrWhiteSpace(_logs.Text) ? null : _logs.Text;
    protected override string UndoLogSuffix => Mp4Placer.LogSuffix;
    protected override void DropPlan() => (_plan, _planOptions) = (null, null);

    protected override async Task PreviewAsync()
    {
        if (!Directory.Exists(_source.Text) || !Directory.Exists(_converted.Text)
            || string.IsNullOrWhiteSpace(_output.Text) || string.IsNullOrWhiteSpace(_logs.Text))
        {
            MessageBox.Show(this, "원본 MOV 폴더와 변환 MP4 폴더가 있는지, 출력 폴더와 로그 폴더를 지정했는지 확인하세요.", Text);
            return;
        }
        ClearPlan();
        var options = new Mp4PlaceOptions
        {
            SourceRoot = _source.Text,
            ConvertedDirectory = _converted.Text,
            OutputRoot = _output.Text,
            LogDirectory = _logs.Text,
            DurationTolerance = (double)_tolerance.Value,
            RestoreModifiedTime = _restoreTime.Checked,
        };
        await BusyAsync(async (progress, ct) =>
        {
            var plan = await Task.Run(() => Mp4Placer.BuildPlan(options, progress, ct), ct);
            (_plan, _planOptions) = (plan, options);
            ShowPlan(plan, options);
            _status.Text = "[미리보기] " + Summary(plan, Mp4Status.Matched, "이동 예정");
        });
    }

    protected override async Task RunAsync()
    {
        if (_plan is not { } plan || _planOptions is not { } options) return;
        int count = plan.Items.Count(i => i.IsPlanned);
        if (!Confirm($"MP4 {count}개를 원본 MOV와 같은 폴더 구조로 옮길까요?\n나머지 {plan.Items.Count - count}개는 옮기지 않습니다.")) return;

        await MoveAsync(async (progress, ct) =>
        {
            var result = await Task.Run(() => Mp4Placer.Execute(plan, options, progress, ct));
            ShowPlan(result, options);
            int left = result.Items.Count(i => i.IsPlanned);
            _status.Text = (left > 0 ? $"취소됨 (남음 {left}) - " : "") + Summary(result, Mp4Status.Moved, "이동");
        });
    }

    private void ShowPlan(Mp4Plan plan, Mp4PlaceOptions options)
    {
        string Relative(string path) => Path.GetRelativePath(options.SourceRoot, path);

        // 확인이 필요한 항목을 위에 보여 준다
        var rows = plan.Items
            .OrderBy(i => i.Status is Mp4Status.Matched or Mp4Status.Moved)
            .Select(i => new[]
            {
                Path.GetFileName(i.Mp4), StatusText(i.Status), Seconds(i),
                i.Mov is null ? "" : Relative(i.Mov), TargetOrReason(i),
            }).ToList();
        int problems = plan.Items.Count(i => i.Status is not (Mp4Status.Matched or Mp4Status.Moved));
        rows.InsertRange(problems, plan.NotConverted.Select(m => new[]
        {
            Path.GetFileName(m), "변환본 없음", "", Relative(m), "이 원본에 해당하는 MP4가 출력 폴더에 없음",
        }));
        ShowRows(rows);
    }

    private static string Summary(Mp4Plan plan, Mp4Status main, string label)
    {
        int Count(Mp4Status s) => plan.Items.Count(i => i.Status == s);
        return $"{label} {Count(main)} / 충돌 {Count(Mp4Status.Conflict)} / 짝 없음 {Count(Mp4Status.NoSource)} / "
             + $"길이 불일치 {Count(Mp4Status.DurationMismatch)} / 후보 여러 개 {Count(Mp4Status.Ambiguous)} / "
             + $"읽기 오류 {Count(Mp4Status.ReadError)} / 실패 {Count(Mp4Status.Failed)} / 변환본 없는 원본 {plan.NotConverted.Count}";
    }
}
