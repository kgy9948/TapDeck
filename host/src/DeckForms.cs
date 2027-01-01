using System.Text.Json.Nodes;
using PcLink.UI;

namespace PcLink;

/// <summary>1.10 의 덱 창들: 누를 때 묻기 · 덱 파일 살펴보기 · 누름 기록 · 타이머와 세기 편집</summary>
static class DeckForms
{
    static ListView Lv(params (string name, int w)[] cols)
    {
        var l = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.None, Dock = DockStyle.Fill, BackColor = TCard.CardFill, ForeColor = T.Cur.Text, BorderStyle = BorderStyle.FixedSingle, ShowItemToolTips = true };
        foreach (var (n, w) in cols) l.Columns.Add(n, T.Dpi(w));
        // 마지막 칸은 남는 너비만큼 (가로 굴림 막대가 생기지 않게)
        l.Resize += (s, e) => { int used = 0; for (int i = 0; i < l.Columns.Count - 1; i++) used += l.Columns[i].Width; l.Columns[^1].Width = Math.Max(T.Dpi(120), l.ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth); };
        HostWindow.DarkBars(l); return l;
    }
    static Color Red => T.Cur.Dark ? Color.FromArgb(255, 128, 128) : Color.FromArgb(190, 40, 45);

    /// <summary>물어본 값들. 취소하면 null</summary>
    public static JsonObject Ask(IWin32Window owner, List<Fill.Ask> asks) { using var f = AskForm(asks, out var get); return f.ShowDialog(owner) == DialogResult.OK ? get() : null; }
    internal static ThemedForm AskForm(List<Fill.Ask> asks, out Func<JsonObject> get)
    {
        var f = DeckTools.Form("값을 적어 주세요", 420, 150 + Math.Min(asks.Count, 6) * 62); var boxes = new List<(string, Control)>();
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        foreach (var q in asks)
        {
            flow.Controls.Add(new Label { Text = I18n.Exactly(q.Name), AutoSize = true, MaximumSize = new Size(T.Dpi(360), 0), ForeColor = T.Cur.SubText, Margin = new Padding(0, 8, 0, 2) });
            Control c; if (q.Choices.Count > 0) { var b = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = T.Cur.Window, ForeColor = T.Cur.Text }; foreach (var x in q.Choices) b.Items.Add(x); b.SelectedIndex = 0; c = b; } else c = DeckTools.Box(q.Default ?? "", "", 360);
            c.Width = T.Dpi(360); c.AccessibleName = q.Name; flow.Controls.Add(c); boxes.Add((q.Name, c));
        }
        var (ok, _) = DeckTools.OkRow(f); f.AcceptButton = ok; f.Controls.Add(flow); flow.BringToFront(); f.Padding = new Padding(16, f.Padding.Top + 8, 16, 12);
        f.Shown += (s, e) => { if (boxes.Count > 0) { boxes[0].Item2.Focus(); (boxes[0].Item2 as TextBox)?.SelectAll(); } };
        get = () => { var o = new JsonObject(); foreach (var (n, c) in boxes) o[n] = c is ComboBox b ? (string)b.SelectedItem : c.Text; return o; }; return f;
    }

    /// <summary>버튼을 눌러 실행하되, 값을 묻는 버튼이면 이 PC 에서 묻는다. 취소하면 null</summary>
    public static async Task<string> Press(Control owner, string key, JsonNode a)
    {
        try { return await Program.Deck.Press(key, a); }
        catch (NeedValues q) { var v = Ask(owner, q.Asks); return v == null ? null : await Program.Deck.Press(key, a, v); }
    }

    /// <summary>가져올 덱이 하는 일을 보여 주고, 그대로 · 위험한 동작을 빼고 · 그만두기를 고르게 한다 (null = 그만두기)</summary>
    public static JsonObject Review(IWin32Window owner, JsonObject doc) { using var f = ReviewForm(doc, out var get); return f.ShowDialog(owner) == DialogResult.OK ? get() : null; }
    internal static ThemedForm ReviewForm(JsonObject doc, out Func<JsonObject> get)
    {
        var l = DeckReview.Look(doc); int n = DeckReview.Buttons(doc).Count(), risky = l.Count(x => x.risk >= 2); var got = doc;
        var f = DeckTools.Form("덱 파일 살펴보기", 820, 540); var lv = Lv(("", 170), ("", 190), ("", 380));
        var head = DeckTools.Cap(risky == 0 ? $"버튼 {n}개. 프로그램을 켜거나 글자를 치는 버튼은 없습니다." : $"버튼 {n}개 가운데 PC 에서 프로그램을 켜거나, 글자를 치거나, 밖으로 요청을 보내는 동작이 {risky}개 있습니다. 모르는 사람이 만든 덱이면 아래를 읽어 보고 정하세요.", 760); head.Dock = DockStyle.Top; head.Padding = new Padding(0, 0, 0, 8);
        foreach (var x in l) lv.Items.Add(new ListViewItem(new[] { I18n.Exactly(x.label.Length > 0 ? x.label : "-"), I18n.T(x.what), I18n.Exactly(x.detail.Replace("\r", "").Replace('\n', ' ')) }) { ForeColor = x.risk >= 2 ? Red : T.Cur.Text, ToolTipText = x.page + " · " + x.label + "\n" + x.detail });
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var no = DeckTools.Btn("취소"); no.DialogResult = DialogResult.Cancel; var all = DeckTools.Btn(risky == 0 ? "가져오기" : "그대로 가져오기"); var safe = DeckTools.Btn("위험할 수 있는 동작 빼고 가져오기"); safe.Visible = risky > 0;
        var main = risky > 0 ? safe : all; main.BackColor = T.Cur.Accent; main.ForeColor = Color.White;
        row.Controls.AddRange(new Control[] { no, all, safe }); f.CancelButton = no;
        f.Controls.Add(lv); f.Controls.Add(head); f.Controls.Add(row); lv.BringToFront(); f.Padding = new Padding(16, f.Padding.Top + 8, 16, 12);
        all.Click += (s, e) => f.DialogResult = DialogResult.OK;
        safe.Click += (s, e) => { got = doc.DeepClone().AsObject(); DeckReview.Defuse(got); f.DialogResult = DialogResult.OK; };
        get = () => got; return f;
    }

    /// <summary>최근에 누른 버튼들. 되돌릴 수 있는 것은 여기서도 되돌린다</summary>
    internal static ThemedForm LogForm()
    {
        var f = DeckTools.Form("누름 기록", 860, 540); var lv = Lv(("", 130), ("", 150), ("", 190), ("", 330)); List<PressLog.Press> shown = new();
        var head = DeckTools.Cap("어느 기기에서 무엇을 눌렀는지 보여 줍니다. 기록은 저장하지 않으며 TapDeck 을 끄면 사라집니다. 입력한 글자와 명령의 내용은 적지 않습니다.", 800); head.Dock = DockStyle.Top; head.Padding = new Padding(0, 0, 0, 8);
        var keep = new CheckBox { Text = "누름 기록 남기기 (되돌리기에도 씁니다)", AutoSize = true, ForeColor = T.Cur.Text, Checked = PressLog.On, Margin = new Padding(3, 8, 18, 3) };
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var no = DeckTools.Btn("닫기"); no.DialogResult = DialogResult.Cancel; var undo = DeckTools.Btn("되돌리기"); undo.Enabled = false; var clear = DeckTools.Btn("기록 지우기"); row.Controls.AddRange(new Control[] { no, undo, clear, keep }); f.CancelButton = no;
        var say = DeckTools.Cap("", 800); say.Dock = DockStyle.Bottom;
        f.Controls.Add(lv); f.Controls.Add(head); f.Controls.Add(say); f.Controls.Add(row); lv.BringToFront(); f.Padding = new Padding(16, f.Padding.Top + 8, 16, 12);
        string sig = null;
        void Fill()
        {
            var l = PressLog.List(); string now = string.Join("|", l.Select(p => p.N + ":" + p.Times + p.Undone + p.Ok + p.Message + PressLog.Offer(p))); if (now == sig) return; sig = now;
            int sel = lv.SelectedIndices.Count > 0 && lv.SelectedIndices[0] < shown.Count ? shown[lv.SelectedIndices[0]].N : -1; shown = l; lv.BeginUpdate(); lv.Items.Clear();
            foreach (var p in l)
            {
                string offer = PressLog.Offer(p), last = p.Undone ? I18n.T("되돌렸습니다") : !p.Ok ? I18n.T(p.Message) : offer != null ? I18n.T("되돌리면: ") + offer : I18n.T(p.Message);
                lv.Items.Add(new ListViewItem(new[] { p.At.ToString("HH:mm:ss") + (p.Times > 1 ? " ×" + p.Times : ""), I18n.Exactly(p.By), I18n.Exactly(p.Label), I18n.T(p.What) + "  ·  " + last }) { Selected = p.N == sel, ForeColor = p.Ok ? p.Undone ? T.Cur.SubText : T.Cur.Text : Red });
            }
            if (l.Count == 0) lv.Items.Add(new ListViewItem(new[] { "", "", "", I18n.T(PressLog.On ? "아직 누른 버튼이 없습니다" : "누름 기록이 꺼져 있습니다") }) { ForeColor = T.Cur.SubText });
            lv.EndUpdate();
        }
        void Pick() => undo.Enabled = lv.SelectedIndices.Count > 0 && lv.SelectedIndices[0] < shown.Count && PressLog.Offer(shown[lv.SelectedIndices[0]]) != null;
        lv.SelectedIndexChanged += (s, e) => Pick();
        undo.Click += async (s, e) => { if (lv.SelectedIndices.Count == 0 || lv.SelectedIndices[0] >= shown.Count) return; undo.Enabled = false; try { say.Text = await PressLog.Undo(shown[lv.SelectedIndices[0]].N); } catch (Exception ex) { say.Text = ex.Message; } Fill(); Pick(); };
        clear.Click += (s, e) => { PressLog.Clear(); Fill(); Pick(); };
        keep.CheckedChanged += (s, e) => { Program.Cfg.PressLog = keep.Checked; Program.Cfg.Save(); if (!keep.Checked) PressLog.Clear(); sig = null; Fill(); };
        var t = new System.Windows.Forms.Timer { Interval = 1000 }; t.Tick += (s, e) => { Fill(); Pick(); }; f.Shown += (s, e) => t.Start(); f.Disposed += (s, e) => t.Dispose();
        Fill(); return f;
    }

    static int Int(JsonNode a, string k, int def) => int.TryParse((a as JsonObject)?[k]?.ToString(), out int v) ? v : def;
    static NumericUpDown Num(int v, int min, int max) { var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(v, min, max), Width = T.Dpi(90), BackColor = T.Cur.Window, ForeColor = T.Cur.Text }; n.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true; return n; }
    static void Row(Control body, string label, params Control[] c) { body.Controls.Add(DeckTools.Cap(label, 470)); if (c.Length == 1) { body.Controls.Add(c[0]); return; } var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty }; foreach (var x in c) { x.Margin = new Padding(0, 3, 8, 3); r.Controls.Add(x); } body.Controls.Add(r); }
    static Label Word(string t) => new() { Text = t, AutoSize = true, ForeColor = T.Cur.Text, Padding = new Padding(0, 4, 0, 0) };

    /// <summary>타이머 · 세기 동작의 칸. 돌려주는 함수 = 지금 칸의 동작</summary>
    public static Func<JsonObject> MarkFields(IWin32Window owner, Control body, string type, JsonObject cur)
    {
        cur = (string)cur?["type"] == type ? cur : null; string S(string k) => cur?[k]?.ToString() ?? "";
        var name = DeckTools.Box(S("name"), "비우면 이 버튼만의 값", 470);
        if (type == "count")
        {
            string op = S("op") == "set" ? "set" : "add";
            var by = Num(Int(cur, "by", 1), -9999, 9999); var to = Num(Int(cur, "to", 0), -999999, 999999); var r1 = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = Padding.Empty }; var r2 = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = Padding.Empty };
            Row(r1, "한 번에 더할 수 (빼려면 -1)", by); Row(r2, "맞출 수", to); void Show() { r1.Visible = op == "add"; r2.Visible = op == "set"; }
            Row(body, "누르면", DeckTools.Pick(new Dictionary<string, string> { ["add"] = "세기 (더하기 · 빼기)", ["set"] = "정한 수로 맞추기" }, op, 300, v => { op = v; Show(); })); body.Controls.Add(r1); body.Controls.Add(r2); Show();
            Row(body, "이름 (같은 이름의 버튼끼리 한 수를 함께 셈)", name); body.Controls.Add(DeckTools.Cap("버튼에 센 수가 보입니다. 길게 누르기를 따로 정하지 않으면 길게 눌러 0 으로 돌립니다.", 470));
            return () => { var a = new JsonObject { ["type"] = "count", ["op"] = op }; if (op == "set") a["to"] = (int)to.Value; else a["by"] = (int)by.Value; if (name.Text.Trim().Length > 0) a["name"] = name.Text.Trim(); return a; };
        }
        bool up = S("up") is "true" or "True"; string top = S("op") is "start" or "reset" or "add" ? S("op") : "toggle"; int sec = Int(cur, "sec", 300); var done = (cur?["done"] as JsonObject)?.DeepClone().AsObject();
        var min = Num(sec / 60, 0, 1440); var s2 = Num(sec % 60, 0, 59); var add = Num(Int(cur, "by", 60), -3600, 3600); var title = DeckTools.Box(S("title"), "예: 컵라면", 470);
        var down = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty }; var more = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        var sum = Word(DeckEditor.Summary(done)); var ed = DeckTools.Btn("편집…"); var rm = DeckTools.Btn("없음");
        ed.Click += (s, e) => { var r = ActionDialog.Edit(owner, done); if (r != null) { done = r; sum.Text = DeckEditor.Summary(r); } }; rm.Click += (s, e) => { done = null; sum.Text = DeckEditor.Summary(null); };
        Row(down, "시간", min, Word("분"), s2, Word("초")); Row(down, "끝났을 때 알림에 보일 이름 (선택)", title); Row(down, "끝나면 할 동작 (선택)", sum, ed, rm); Row(more, "더할 시간 (초, 빼려면 -)", add);
        void Look() { down.Visible = !up; more.Visible = top == "add"; }
        Row(body, "종류", DeckTools.Pick(new Dictionary<string, string> { ["down"] = "타이머 (남은 시간)", ["up"] = "스톱워치 (흐른 시간)" }, up ? "up" : "down", 300, v => { up = v == "up"; Look(); })); body.Controls.Add(down);
        Row(body, "누르면", DeckTools.Pick(new Dictionary<string, string> { ["toggle"] = "시작 · 잠깐 멈춤", ["start"] = "처음부터 시작", ["add"] = "시간 더하기", ["reset"] = "처음으로" }, top, 300, v => { top = v; Look(); })); body.Controls.Add(more);
        Row(body, "이름 (같은 이름의 버튼끼리 한 타이머를 함께 씀)", name); body.Controls.Add(DeckTools.Cap("남은 시간이 버튼에 보이고, 끝나면 PC 에 알림이 뜹니다. 길게 누르기를 따로 정하지 않으면 길게 눌러 처음으로 돌립니다.", 470)); Look();
        return () =>
        {
            var a = new JsonObject { ["type"] = "timer", ["op"] = top }; if (up) a["up"] = true; else { a["sec"] = Math.Max(1, (int)min.Value * 60 + (int)s2.Value); if (title.Text.Trim().Length > 0) a["title"] = title.Text.Trim(); if (done != null) a["done"] = done.DeepClone(); }
            if (top == "add") a["by"] = (int)add.Value; if (name.Text.Trim().Length > 0) a["name"] = name.Text.Trim(); return a;
        };
    }
    public const string VarsHint = "글자 안에 {묻기:이름} 을 적으면 누를 때 물어봅니다. {묻기:채널|일반,개발} 처럼 적으면 고르게 하고, {날짜} {시각} {클립보드} {세기:이름} 도 그때의 값으로 바뀝니다.";
}
