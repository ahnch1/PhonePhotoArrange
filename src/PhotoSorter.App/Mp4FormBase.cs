using PhotoSorter.Core;

namespace PhotoSorter.App;

/// <summary>MP4 를 옮기는 창의 공통 부분: 폴더 선택, 미리보기 → 이동, 취소, 되돌리기, 결과 목록</summary>
internal abstract class Mp4FormBase : Form
{
    protected readonly Button _preview = new() { Text = "1. 미리보기", AutoSize = true };
    protected readonly Button _run = new() { Text = "2. MP4 이동", AutoSize = true, Enabled = false };
    protected readonly Button _cancel = new() { Text = "취소", AutoSize = true, Enabled = false };
    protected readonly Button _undo = new() { AutoSize = true };
    protected readonly ProgressBar _bar = new() { Dock = DockStyle.Fill };
    protected readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    protected readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true };

    private readonly Control[] _inputs;
    private List<string[]> _rows = [];
    private CancellationTokenSource? _cts;

    /// <summary>파일을 옮겼는지 여부. 메인 화면의 미리보기를 다시 해야 하는지 판단한다.</summary>
    public bool Changed { get; private set; }

    protected Mp4FormBase(
        string title, string guide, string undoText,
        (string Label, TextBox Box)[] folders, Control[] options, (string Title, int Width)[] columns)
    {
        Text = title;
        _status.Text = guide;
        _undo.Text = undoText;
        ClientSize = new Size(1000, 600);
        MinimumSize = new Size(760, 420);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < folders.Length; i++)
            MainForm.AddFolderRow(top, i, folders[i].Label, folders[i].Box);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([_preview, _run, _cancel, _undo, .. options]);
        top.Controls.Add(buttons, 0, folders.Length);
        top.SetColumnSpan(buttons, 3);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 56, RowCount = 2, Padding = new Padding(8, 0, 8, 4) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.Controls.Add(_bar, 0, 0);
        bottom.Controls.Add(_status, 0, 1);

        foreach (var (name, width) in columns) _list.Columns.Add(name, width);
        _list.RetrieveVirtualItem += (_, e) => e.Item = new ListViewItem(_rows[e.ItemIndex]);

        Controls.Add(_list);
        Controls.Add(bottom);
        Controls.Add(top);

        _preview.Click += async (_, _) => await PreviewAsync();
        _run.Click += async (_, _) => await RunAsync();
        _undo.Click += async (_, _) => await UndoAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();

        // 설정이 바뀌면 미리보기를 다시 해야 한다
        foreach (var (_, box) in folders) box.TextChanged += (_, _) => ClearPlan();
        foreach (var option in options)
        {
            if (option is CheckBox check) check.CheckedChanged += (_, _) => ClearPlan();
            if (option is NumericUpDown number) number.ValueChanged += (_, _) => ClearPlan();
        }
        _inputs = [_preview, _undo, .. folders.Select(f => f.Box), .. options];

        FormClosing += (_, e) =>
        {
            if (_cts is null) return;
            _cts.Cancel();
            e.Cancel = true; // 파일 작업이 끝난 뒤에 닫을 수 있도록
        };
    }

    /// <summary>실행할 수 있는 계획이 있는지 여부</summary>
    protected abstract bool HasWork { get; }
    protected abstract string? UndoLogDirectory { get; }
    protected abstract string UndoLogSuffix { get; }
    protected abstract void DropPlan();
    protected abstract Task PreviewAsync();
    protected abstract Task RunAsync();

    protected static Label OptionLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(12, 6, 0, 0) };

    protected static string Seconds(Mp4Item item) => item.Seconds is { } s ? $"{s:F3}초" : "";

    protected static string TargetOrReason(Mp4Item item) =>
        item.Detail is null ? item.Target ?? "" : item.Target is null ? item.Detail : $"{item.Detail}: {item.Target}";

    protected static string StatusText(Mp4Status status) => status switch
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

    protected void ClearPlan()
    {
        DropPlan();
        ShowRows([]);
        _run.Enabled = false;
    }

    protected void ShowRows(List<string[]> rows)
    {
        _list.VirtualListSize = 0;
        _rows = rows;
        _list.VirtualListSize = rows.Count;
    }

    protected bool Confirm(string question) =>
        MessageBox.Show(this, question, Text, MessageBoxButtons.OKCancel) == DialogResult.OK;

    /// <summary>파일을 옮기는 작업. 같은 계획을 두 번 실행하지 않도록 계획을 먼저 버린다.</summary>
    protected Task MoveAsync(Func<IProgress<(int Done, int Total)>, CancellationToken, Task> work) =>
        BusyAsync((progress, ct) =>
        {
            Changed = true;
            DropPlan();
            return work(progress, ct);
        });

    private async Task UndoAsync()
    {
        var log = UndoLogDirectory is { } directory ? SortExecutor.FindLastLog(directory, "*" + UndoLogSuffix) : null;
        if (log is null)
        {
            MessageBox.Show(this, "되돌릴 이동 기록이 없습니다.", Text);
            return;
        }
        if (!Confirm($"{Path.GetFileName(log)} 작업을 되돌릴까요?")) return;

        await MoveAsync(async (_, _) =>
        {
            var result = await Task.Run(() => SortExecutor.Undo(log));
            ClearPlan();
            _status.Text = $"{result.Done}개를 이동 전 위치로 되돌림, 오류 {result.Errors.Count}개";
            if (result.Errors.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, result.Errors.Take(20)), "오류");
        });
    }

    protected async Task BusyAsync(Func<IProgress<(int Done, int Total)>, CancellationToken, Task> work)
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
        foreach (var c in _inputs) c.Enabled = !busy;
        _run.Enabled = !busy && HasWork;
        _cancel.Enabled = busy;
        _list.Enabled = !busy;
    }
}
