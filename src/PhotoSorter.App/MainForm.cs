using PhotoSorter.Core;

namespace PhotoSorter.App;

internal sealed class MainForm : Form
{
    private readonly TextBox _source = new() { Dock = DockStyle.Fill };
    private readonly TextBox _target = new() { Dock = DockStyle.Fill };
    private readonly CheckBox _subfolders = new() { Text = "하위 폴더도 검색", AutoSize = true, Checked = true };
    private readonly CheckBox _copy = new() { Text = "복사 (원본 유지)", AutoSize = true };
    private readonly CheckBox _lookup = new() { Text = "지역 이름 조회 (GPS 좌표를 OpenStreetMap에 전송)", AutoSize = true, Checked = true };
    private readonly CheckBox _discardMov = new() { Text = "HEIC와 이름이 같은 MOV는 휴지통으로 삭제 (라이브 포토 영상)", AutoSize = true };
    private readonly Button _preview = new() { Text = "1. 미리보기", AutoSize = true };
    private readonly Button _run = new() { Text = "2. 정리 실행", AutoSize = true, Enabled = false };
    private readonly Button _undo = new() { Text = "마지막 이동 되돌리기", AutoSize = true };
    private readonly Button _placeMp4 = new() { Text = "MP4 추가 이동...", AutoSize = true };
    private readonly Button _estimateMp4 = new() { Text = "영상 위치 추정...", AutoSize = true };
    private readonly Button _cancel = new() { Text = "취소", AutoSize = true, Enabled = false };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Text = "원본 폴더와 저장 폴더를 선택하세요." };
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true };

    private List<PlanItem> _plan = [];
    private SortOptions? _planOptions;
    private CancellationTokenSource? _cts;

    public MainForm()
    {
        Text = "사진 정리";
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("PhotoSorter.ico")!)
            Icon = new Icon(icon);
        ClientSize = new Size(1000, 640);
        MinimumSize = new Size(760, 420);
        AutoScaleMode = AutoScaleMode.Dpi;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AddFolderRow(top, 0, "원본 폴더", _source);
        AddFolderRow(top, 1, "저장 폴더", _target);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([_preview, _run, _cancel, _undo, _placeMp4, _estimateMp4, _subfolders, _copy, _lookup, _discardMov]);
        top.Controls.Add(buttons, 0, 2);
        top.SetColumnSpan(buttons, 3);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 56, RowCount = 2, Padding = new Padding(8, 0, 8, 4) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.Controls.Add(_bar, 0, 0);
        bottom.Controls.Add(_status, 0, 1);

        foreach (var (title, width) in new[] { ("파일", 220), ("분류", 60), ("촬영일시", 140), ("날짜 근거", 90), ("지역", 160), ("이동할 폴더", 420) })
            _list.Columns.Add(title, width);
        _list.RetrieveVirtualItem += (_, e) => e.Item = ToRow(_plan[e.ItemIndex]);

        Controls.Add(_list);
        Controls.Add(bottom);
        Controls.Add(top);

        _preview.Click += async (_, _) => await PreviewAsync();
        _run.Click += async (_, _) => await RunAsync();
        _undo.Click += async (_, _) => await UndoAsync();
        _placeMp4.Click += (_, _) => ShowMp4Form(folder => new Mp4PlaceForm(folder));
        _estimateMp4.Click += (_, _) => ShowMp4Form(folder => new Mp4EstimateForm(folder));
        _cancel.Click += (_, _) => _cts?.Cancel();

        // 설정이 바뀌면 미리보기를 다시 해야 한다
        _source.TextChanged += (_, _) => ClearPlan();
        _target.TextChanged += (_, _) => ClearPlan();
        _subfolders.CheckedChanged += (_, _) => ClearPlan();
        _copy.CheckedChanged += (_, _) => ClearPlan();
        _lookup.CheckedChanged += (_, _) => ClearPlan();
        _discardMov.CheckedChanged += (_, _) => ClearPlan();

        FormClosing += (_, e) =>
        {
            if (_cts is null) return;
            _cts.Cancel();
            e.Cancel = true; // 파일 작업이 끝난 뒤에 닫을 수 있도록
        };
    }

    internal static void AddFolderRow(TableLayoutPanel panel, int row, string label, TextBox box)
    {
        var browse = new Button { Text = "찾아보기...", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { InitialDirectory = box.Text };
            if (dialog.ShowDialog() == DialogResult.OK) box.Text = dialog.SelectedPath;
        };
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        panel.Controls.Add(box, 1, row);
        panel.Controls.Add(browse, 2, row);
    }

    private ListViewItem ToRow(PlanItem p) => new(new string[]
    {
        Path.GetFileName(p.Media.Path),
        p.Media.Category == MediaCategory.Camera ? "카메라" : "기타",
        p.Media.TakenAt.ToString("yyyy-MM-dd HH:mm"),
        p.Media.DateSource,
        p.Region ?? "",
        p.DiscardWithStill is null ? p.TargetDirectory
            : _planOptions is { Copy: true } ? "(복사하지 않음)" : "(휴지통으로 삭제)",
    });

    private void ClearPlan()
    {
        _plan = [];
        _planOptions = null;
        _list.VirtualListSize = 0;
        _run.Enabled = false;
    }

    private async Task PreviewAsync()
    {
        if (!Directory.Exists(_source.Text) || string.IsNullOrWhiteSpace(_target.Text))
        {
            MessageBox.Show(this, "원본 폴더와 저장 폴더를 지정하세요.", Text);
            return;
        }
        ClearPlan();
        var options = new SortOptions
        {
            SourceDirectory = _source.Text,
            TargetDirectory = _target.Text,
            IncludeSubdirectories = _subfolders.Checked,
            Copy = _copy.Checked,
            DiscardLivePhotoMov = _discardMov.Checked,
        };
        bool lookup = _lookup.Checked;

        await BusyAsync(async (progress, ct) =>
        {
            using var geocoder = lookup ? new NominatimGeocoder() : null;
            var plan = await Task.Run(() => new SortPlanner(geocoder).BuildAsync(options, progress, ct), ct);
            _planOptions = options;
            _plan = plan;
            _list.VirtualListSize = plan.Count;
            _status.Text = $"총 {plan.Count}개 (카메라 {plan.Count(p => p.Media.Category == MediaCategory.Camera)}개, "
                         + $"위치확인실패 {plan.Count(p => p.Region == SortPlanner.LookupFailed)}개). 확인 후 '정리 실행'을 누르세요.";
        });
    }

    private async Task RunAsync()
    {
        if (_planOptions is not { } options) return;
        var verb = options.Copy ? "복사" : "이동";
        int discard = _plan.Count(p => p.DiscardWithStill is not null);
        var discardLabel = options.Copy ? "복사하지 않은 MOV" : "휴지통으로 보낸 MOV";
        var question = $"{_plan.Count - discard}개 파일을 {verb}할까요?";
        if (discard > 0)
            question += options.Copy
                ? $"\n\n라이브 포토 MOV {discard}개는 복사하지 않습니다. (원본 유지)"
                : $"\n\n라이브 포토 MOV {discard}개는 휴지통으로 보냅니다.\n이 파일은 '마지막 이동 되돌리기'로 복원되지 않습니다.";
        if (MessageBox.Show(this, question, Text,
                MessageBoxButtons.OKCancel) != DialogResult.OK) return;

        await BusyAsync(async (progress, ct) =>
        {
            var plan = _plan;
            var result = await Task.Run(() => SortExecutor.Execute(plan, options, progress, ct));
            ClearPlan();
            Report($"{verb} {result.Done}개, 중복으로 건너뜀 {result.Duplicates}개"
                 + (discard > 0 ? $", {discardLabel} {result.Discarded}개" : ""), result);
        });
    }

    private async Task UndoAsync()
    {
        var log = string.IsNullOrWhiteSpace(_target.Text) ? null : SortExecutor.FindLastMoveLog(_target.Text);
        if (log is null)
        {
            MessageBox.Show(this, "저장 폴더에 되돌릴 이동 기록이 없습니다.", Text);
            return;
        }
        if (MessageBox.Show(this, $"{Path.GetFileName(log)} 작업을 되돌릴까요?", Text,
                MessageBoxButtons.OKCancel) != DialogResult.OK) return;

        await BusyAsync(async (_, _) =>
        {
            var result = await Task.Run(() => SortExecutor.Undo(log));
            ClearPlan();
            Report($"{result.Done}개를 원래 위치로 되돌림", result);
        });
    }

    /// <summary>MP4 를 옮기는 별도 창을 연다. 폴더 기본값은 저장 폴더를 기준으로 채운다.</summary>
    private void ShowMp4Form(Func<string, Mp4FormBase> create)
    {
        const string defaultBase = @"E:\프로그램출력";
        var baseDirectory = !string.IsNullOrWhiteSpace(_target.Text) ? _target.Text
            : Directory.Exists(defaultBase) ? defaultBase : "";
        using var form = create(baseDirectory);
        form.Icon = Icon;
        form.ShowDialog(this);
        if (form.Changed) ClearPlan();
    }

    private void Report(string summary, SortResult result)
    {
        _status.Text = $"{summary}, 오류 {result.Errors.Count}개";
        if (result.Errors.Count > 0)
            MessageBox.Show(this, string.Join(Environment.NewLine, result.Errors.Take(20)), "오류");
    }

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
        foreach (Control c in new Control[] { _preview, _undo, _placeMp4, _estimateMp4, _source, _target, _subfolders, _copy, _lookup, _discardMov })
            c.Enabled = !busy;
        _run.Enabled = !busy && _plan.Count > 0;
        _cancel.Enabled = busy;
        _list.Enabled = !busy;
    }
}
