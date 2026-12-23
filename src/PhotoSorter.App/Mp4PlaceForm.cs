using PhotoSorter.Core;

namespace PhotoSorter.App;

/// <summary>변환 MP4 를 원본 MOV 와 같은 연\월\일_지역 폴더로 옮기는 창</summary>
internal sealed class Mp4PlaceForm : Form
{
    private readonly TextBox _source = new() { Dock = DockStyle.Fill };
    private readonly TextBox _converted = new() { Dock = DockStyle.Fill };
    private readonly TextBox _output = new() { Dock = DockStyle.Fill };
    private readonly TextBox _logs = new() { Dock = DockStyle.Fill };
    private readonly Button _preview = new() { Text = "1. 미리보기", AutoSize = true };
    private readonly Button _run = new() { Text = "2. MP4 이동", AutoSize = true, Enabled = false };
    private readonly Button _cancel = new() { Text = "취소", AutoSize = true, Enabled = false };
    private readonly Button _undo = new() { Text = "마지막 MP4 이동 되돌리기", AutoSize = true };
    private readonly CheckBox _restoreTime = new() { Text = "수정 날짜를 촬영 시각으로 복원", AutoSize = true, Checked = true };
    private readonly NumericUpDown _tolerance = new() { DecimalPlaces = 1, Increment = 0.1m, Maximum = 5, Value = 0.3m, Width = 60 };
    private readonly CheckBox _estimate = new() { Text = "원본 MOV가 없으면 앞뒤 번호의 사진으로 폴더 추정", AutoSize = true };
    private readonly NumericUpDown _range = new() { Minimum = 1, Maximum = 100, Value = 10, Width = 60 };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Text = "폴더를 확인하고 미리보기를 누르세요. 원본 MOV는 옮기거나 바꾸지 않습니다." };
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true };

    private Mp4Plan? _plan;
    private Mp4PlaceOptions? _planOptions;
    private List<string[]> _rows = [];
    private CancellationTokenSource? _cts;

    /// <summary>파일을 옮겼는지 여부. 메인 화면의 미리보기를 다시 해야 하는지 판단한다.</summary>
    public bool Changed { get; private set; }

    public Mp4PlaceForm(string baseDirectory)
    {
        Text = "변환 MP4 추가 이동";
        ClientSize = new Size(1000, 600);
        MinimumSize = new Size(760, 420);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            _source.Text = Path.Combine(baseDirectory, "카메라HEIC");
            _converted.Text = Path.Combine(baseDirectory, "카메라Conv");
            _output.Text = Path.Combine(baseDirectory, "카메라");
            _logs.Text = Path.Combine(baseDirectory, SortExecutor.LogFolderName);
        }

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        MainForm.AddFolderRow(top, 0, "원본 MOV 폴더", _source);
        MainForm.AddFolderRow(top, 1, "변환 MP4 폴더", _converted);
        MainForm.AddFolderRow(top, 2, "출력 폴더", _output);
        MainForm.AddFolderRow(top, 3, "로그 폴더", _logs);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([_preview, _run, _cancel, _undo, _restoreTime,
            new Label { Text = "길이 허용 오차(초)", AutoSize = true, Margin = new Padding(12, 6, 0, 0) }, _tolerance,
            _estimate, new Label { Text = "찾을 번호 범위(±)", AutoSize = true, Margin = new Padding(12, 6, 0, 0) }, _range]);
        top.Controls.Add(buttons, 0, 4);
        top.SetColumnSpan(buttons, 3);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 56, RowCount = 2, Padding = new Padding(8, 0, 8, 4) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.Controls.Add(_bar, 0, 0);
        bottom.Controls.Add(_status, 0, 1);

        foreach (var (title, width) in new[] { ("파일", 180), ("판정", 130), ("길이", 80), ("원본 MOV", 270), ("이동할 위치 / 사유", 420) })
            _list.Columns.Add(title, width);
        _list.RetrieveVirtualItem += (_, e) => e.Item = new ListViewItem(_rows[e.ItemIndex]);

        Controls.Add(_list);
        Controls.Add(bottom);
        Controls.Add(top);

        _preview.Click += async (_, _) => await PreviewAsync();
        _run.Click += async (_, _) => await RunAsync();
        _undo.Click += async (_, _) => await UndoAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();

        foreach (var box in new[] { _source, _converted, _output, _logs })
            box.TextChanged += (_, _) => ClearPlan();
        _tolerance.ValueChanged += (_, _) => ClearPlan();
        _estimate.CheckedChanged += (_, _) => ClearPlan();
        _range.ValueChanged += (_, _) => ClearPlan();
        _restoreTime.CheckedChanged += (_, _) => ClearPlan();

        FormClosing += (_, e) =>
        {
            if (_cts is null) return;
            _cts.Cancel();
            e.Cancel = true; // 파일 작업이 끝난 뒤에 닫을 수 있도록
        };
    }

    private void ClearPlan()
    {
        _plan = null;
        _planOptions = null;
        ShowRows([]);
        _run.Enabled = false;
    }

    private void ShowRows(List<string[]> rows)
    {
        _list.VirtualListSize = 0;
        _rows = rows;
        _list.VirtualListSize = rows.Count;
    }

    private async Task PreviewAsync()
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
            EstimateFromNeighbors = _estimate.Checked,
            NeighborRange = (int)_range.Value,
        };
        await BusyAsync(async (progress, ct) =>
        {
            var plan = await Task.Run(() => Mp4Placer.BuildPlan(options, progress, ct), ct);
            _plan = plan;
            _planOptions = options;
            ShowPlan(plan, options);
            _status.Text = "[미리보기] " + Summary(plan, Mp4Status.Matched, "이동 예정");
        });
    }

    private async Task RunAsync()
    {
        if (_plan is not { } plan || _planOptions is not { } options) return;
        int count = plan.Items.Count(i => i.IsPlanned);
        int estimated = plan.Items.Count(i => i.Status == Mp4Status.Estimated);
        var note = estimated > 0 ? $"\n이 중 {estimated}개는 앞뒤 번호의 사진으로 추정한 위치입니다." : "";
        if (MessageBox.Show(this, $"MP4 {count}개를 연\\월\\일_지역 폴더로 옮길까요?{note}\n나머지 {plan.Items.Count - count}개는 옮기지 않습니다.",
                Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;

        await BusyAsync(async (progress, ct) =>
        {
            Changed = true;
            _plan = null; // 같은 계획을 두 번 실행하지 않는다
            var result = await Task.Run(() => Mp4Placer.Execute(plan, options, progress, ct));
            ShowPlan(result, options);
            int left = result.Items.Count(i => i.IsPlanned);
            _status.Text = (left > 0 ? $"취소됨 (남음 {left}) - " : "") + Summary(result, Mp4Status.Moved, "이동");
        });
    }

    private async Task UndoAsync()
    {
        var log = string.IsNullOrWhiteSpace(_logs.Text) ? null
            : SortExecutor.FindLastLog(_logs.Text, "*" + Mp4Placer.LogSuffix);
        if (log is null)
        {
            MessageBox.Show(this, "로그 폴더에 되돌릴 MP4 이동 기록이 없습니다.", Text);
            return;
        }
        if (MessageBox.Show(this, $"{Path.GetFileName(log)} 작업을 되돌릴까요?", Text,
                MessageBoxButtons.OKCancel) != DialogResult.OK) return;

        await BusyAsync(async (_, _) =>
        {
            Changed = true;
            var result = await Task.Run(() => SortExecutor.Undo(log));
            ClearPlan();
            _status.Text = $"{result.Done}개를 이동 전 위치로 되돌림, 오류 {result.Errors.Count}개";
            if (result.Errors.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, result.Errors.Take(20)), "오류");
        });
    }

    private void ShowPlan(Mp4Plan plan, Mp4PlaceOptions options)
    {
        string Relative(string path) => Path.GetRelativePath(options.SourceRoot, path);

        // 확인이 필요한 항목(추정 → 옮기지 않은 것)을 위에 보여 준다
        static int Order(Mp4Item i) => i.Status switch
        {
            Mp4Status.Estimated => 0,
            Mp4Status.Matched or Mp4Status.Moved => 2,
            _ => 1,
        };
        var rows = plan.Items
            .OrderBy(Order)
            .Select(i => new[]
            {
                Path.GetFileName(i.Mp4), Label(i.Status), i.Seconds is { } s ? $"{s:F3}초" : "",
                i.Mov is null ? "" : Relative(i.Mov),
                i.Detail is null ? i.Target ?? "" : i.Target is null ? i.Detail : $"{i.Detail}: {i.Target}",
            }).ToList();
        int problems = plan.Items.Count(i => Order(i) < 2);
        rows.InsertRange(problems, plan.NotConverted.Select(m => new[]
        {
            Path.GetFileName(m), "변환본 없음", "", Relative(m), "이 원본에 해당하는 MP4가 출력 폴더에 없음",
        }));
        ShowRows(rows);
    }

    private static string Summary(Mp4Plan plan, Mp4Status main, string label)
    {
        int Count(Mp4Status s) => plan.Items.Count(i => i.Status == s);
        int estimated = Count(Mp4Status.Estimated), unclear = Count(Mp4Status.EstimateUnclear);
        return $"{label} {Count(main)} / "
             + (estimated + unclear > 0 ? $"추정 {estimated} / 추정 불가 {unclear} / " : "")
             + $"충돌 {Count(Mp4Status.Conflict)} / 짝 없음 {Count(Mp4Status.NoSource)} / "
             + $"길이 불일치 {Count(Mp4Status.DurationMismatch)} / 후보 여러 개 {Count(Mp4Status.Ambiguous)} / "
             + $"읽기 오류 {Count(Mp4Status.ReadError)} / 실패 {Count(Mp4Status.Failed)} / 변환본 없는 원본 {plan.NotConverted.Count}";
    }

    private static string Label(Mp4Status status) => status switch
    {
        Mp4Status.Matched => "이동 예정",
        Mp4Status.Estimated => "추정 (이동 예정)",
        Mp4Status.EstimateUnclear => "추정 불가",
        Mp4Status.Moved => "이동 완료",
        Mp4Status.Failed => "실패",
        Mp4Status.NoSource => "짝 없음",
        Mp4Status.DurationMismatch => "길이 불일치",
        Mp4Status.Ambiguous => "후보 여러 개",
        Mp4Status.ReadError => "읽기 오류",
        Mp4Status.Conflict => "충돌",
        _ => status.ToString(),
    };

    private async Task BusyAsync(Func<IProgress<(int Done, int Total)>, CancellationToken, Task> work)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        SetBusy(true);
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            _bar.Maximum = Math.Max(p.Total, 1);
            _bar.Value = Math.Min(p.Done, _bar.Maximum);
        });
        try { await work(progress, cts.Token); }
        catch (OperationCanceledException) { _status.Text = "취소되었습니다."; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "오류"); }
        finally
        {
            _cts = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        foreach (Control c in new Control[] { _preview, _undo, _source, _converted, _output, _logs, _restoreTime, _tolerance, _estimate, _range })
            c.Enabled = !busy;
        _run.Enabled = !busy && _plan is { } plan && plan.Items.Any(i => i.IsPlanned);
        _cancel.Enabled = busy;
        _list.Enabled = !busy;
    }
}
