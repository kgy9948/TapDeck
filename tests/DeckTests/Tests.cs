using System.Text.Json.Nodes;
using PcLink;

int bad = 0, good = 0;
void Ok(bool ok, string name) { if (ok) good++; else { bad++; Console.WriteLine("FAIL " + name); } }
void Eq(object got, object want, string name) => Ok(Equals(got, want), $"{name}: got <{got}> want <{want}>");
JsonNode J(string s) => JsonNode.Parse(s);

// 창이 필요한 시험은 따로 (DeckTests window): 가려진 창의 조각을 찍고, 꺼내지 않고 누르기
if (args.Contains("window"))
{
    PcLink.Program.Cfg = new HostConfig(); int hits = 0;
    var th = new Thread(() =>
    {
        var f = new Form { Text = "Piece test", StartPosition = FormStartPosition.Manual, Location = new(60, 60), ClientSize = new(500, 300), BackColor = Color.Navy };
        var b = new Button { Bounds = new(300, 200, 120, 60), BackColor = Color.Lime, FlatStyle = FlatStyle.Flat, Text = "" }; b.FlatAppearance.BorderSize = 0; b.Click += (s, e) => hits++; f.Controls.Add(b);
        var cover = new Form { Text = "", StartPosition = FormStartPosition.Manual, Bounds = new(40, 40, 700, 500), BackColor = Color.Red, ShowInTaskbar = false }; f.Shown += (s, e) => cover.Show();
        Application.Run(f);
    }); th.SetApartmentState(ApartmentState.STA); th.IsBackground = true; th.Start(); await Task.Delay(1500);
    var p = new JsonObject { ["app"] = "DeckTests", ["title"] = "piece TEST", ["quiet"] = true, ["w"] = 40, ["h"] = 40 }; Bitmap All() { var q = p.DeepClone(); q["x"] = 0; q["y"] = 0; q["w"] = 5000; q["h"] = 5000; return DeckPiece.Crop(q, 1200); }
    using var all = All(); int bx = -1, by = -1; for (int y = 0; y < all.Height && bx < 0; y++) for (int x = 0; x < all.Width; x++) if (all.GetPixel(x, y).ToArgb() == Color.Lime.ToArgb()) { bx = x; by = y; break; }
    Ok(bx > 0, "a covered window is still drawn"); p["x"] = bx + 20; p["y"] = by + 10; p["ww"] = all.Width; p["wh"] = all.Height; using (var c = DeckPiece.Crop(p, 300)) Eq(c.GetPixel(20, 20).ToArgb(), Color.Lime.ToArgb(), "the picked part");
    await DeckPiece.Click(p, 0.5, 0.5); await Task.Delay(300); Eq(hits, 1, "quiet click reaches the control"); p["x"] = 10; p["y"] = 120; await DeckPiece.Click(p, 0.5, 0.5); await Task.Delay(300); Eq(hits, 1, "beside it does not");
    try { using var x = DeckPiece.Crop(new JsonObject { ["app"] = "DeckTests", ["title"] = "nope" }, 100); Ok(false, "title filter"); } catch (InvalidOperationException) { Ok(true, "title filter"); }
    File.WriteAllText(args[^1], $"{good} ok, {bad} failed"); return bad;
}

// ── 상황 규칙 (폰 앱도 같은 표로 시험) ──
{
    var t = J(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules.json")));
    int n = 0;
    foreach (var c in t["cases"].AsArray())
    {
        var h = DeckRules.Pick(t["deck"], (string)c["exe"], DateTime.Parse((string)c["at"]), (string)c["device"]);
        Eq(h?.Key, (string)c["hit"], "rule " + n); Eq(h?.Page, (string)c["page"], "rule page " + n); n++;
    }
    var d = t["deck"].DeepClone(); d["rulesOn"] = false;
    Ok(DeckRules.Pick(d, "obs64.exe", DateTime.Now, "Desk tablet") == null, "rules off");
    Ok(DeckRules.Pick(J("""{"pages":[{"id":"x"}],"rulesOn":true,"rules":[{"id":"z","page":"x"}]}"""), "", DateTime.Now, "") is { Page: "x" }, "no condition = always");
    Ok(DeckRules.Pick(J("""{"pages":[{"id":"x"}]}"""), "a.exe", DateTime.Now, "") == null, "old deck has no rules");
    Ok(DeckRules.InTime("22:00", "06:00", DateTime.Parse("2026-01-01T03:00")) && !DeckRules.InTime("22:00", "06:00", DateTime.Parse("2026-01-01T12:00")), "over midnight");
    Ok(DeckRules.Minutes("25:00") < 0 && DeckRules.Minutes("abc") < 0 && DeckRules.Minutes("24:00") == 1440, "bad times");
}

// ── 비교 · 하나만 되돌리기 ──
var A = J("""
{ "columns":5, "pages":[
 { "id":"m", "name":"Main", "buttons":[ {"id":"1","label":"One","color":"#111111"}, {"id":"2","label":"Two"}, {"id":"3","label":"Three","kind":"toggle","state":false}, {"id":"4","label":"Four"} ] },
 { "id":"w", "name":"Work", "buttons":[ {"id":"5","label":"Five"} ] } ] }
""");
JsonNode Mut(Action<JsonNode> f) { var d = A.DeepClone(); f(d); return d; }
string Keys(JsonNode b) => string.Join(" ", DeckDiff.Compare(A, b).Select(x => x.What + "=" + x.Key));
bool Back(JsonNode b) { var d = b; for (int i = 0; i < 20; i++) { var c = DeckDiff.Compare(A, d); if (c.Count == 0) return true; d = DeckDiff.Take(A, d, c[0].Key); } return false; }
{
    var M = A["pages"][0]["buttons"];
    Eq(Keys(A), "", "same");
    Eq(Keys(Mut(d => d["pages"][0]["buttons"][2]["state"] = true)), "", "toggle state is not an edit");
    var ch = Mut(d => { d["pages"][0]["buttons"][0]["label"] = "Uno"; d["pages"][0]["buttons"][0]["color"] = "#222222"; });
    Eq(Keys(ch), "changed=btn:1", "changed"); Eq(DeckDiff.Compare(A, ch)[0].Detail, "이름, 색", "what changed");
    Eq(Keys(Mut(d => d["pages"][0]["buttons"].AsArray().RemoveAt(1))), "removed=btn:2", "removed");
    Eq(Keys(Mut(d => d["pages"][0]["buttons"].AsArray().Insert(1, J("""{"id":"9","label":"New"}""")))), "added=btn:9", "added (others not moved)");
    var mv = Mut(d => { var l = d["pages"][0]["buttons"].AsArray(); var x = l[0]; l.RemoveAt(0); l.Add(x); });
    Eq(Keys(mv), "moved=move:1", "one drag = one move");
    var pg = Mut(d => { var x = d["pages"][0]["buttons"][1]; d["pages"][0]["buttons"].AsArray().RemoveAt(1); d["pages"][1]["buttons"].AsArray().Add(x); });
    Eq(Keys(pg), "moved=move:2", "to another page");
    Eq(Keys(Mut(d => d["pages"].AsArray().RemoveAt(1))), "page_removed=page:w", "page removed (its buttons not listed)");
    Eq(Keys(Mut(d => d["columns"] = 6)), "settings=settings", "settings");
    Eq(Keys(Mut(d => { d["pages"][1]["name"] = "Job"; })), "page_changed=pageset:w", "page renamed");
    Eq(Keys(Mut(d => { var x = d["pages"][0]; d["pages"].AsArray().RemoveAt(0); d["pages"].AsArray().Add(x); })), "page_changed=order", "page order");
    var all = Mut(d =>
    {
        d["gap"] = 3; d["pages"][0]["name"] = "Z"; var l = d["pages"][0]["buttons"].AsArray(); l.RemoveAt(3); var x = l[0]; l.RemoveAt(0); d["pages"][1]["buttons"].AsArray().Insert(0, x);
        l.Add(J("""{"id":"8","label":"New"}""")); d["pages"].AsArray().Add(J("""{"id":"q","name":"Q","buttons":[{"id":"7","label":"S"}]}"""));
    });
    foreach (var (b, name) in new[] { (ch, "change"), (mv, "move"), (pg, "page move"), (all, "all"), (Mut(d => d["pages"].AsArray().RemoveAt(0)), "page gone"), (Mut(d => d["pages"][0]["buttons"].AsArray().RemoveAt(0)), "button gone") }) Ok(Back(b), "taking back one by one: " + name);
    var both = Mut(d => { var x = d["pages"][1]["buttons"][0]; d["pages"].AsArray().RemoveAt(1); d["pages"][0]["buttons"].AsArray().Add(x.DeepClone()); });
    var r = DeckDiff.Take(A, both, "page:w");
    Eq(r["pages"].AsArray().SelectMany(p => p["buttons"].AsArray()).Count(b => (string)b["id"] == "5"), 1, "a moved button never doubles");
    var on = Mut(d => { d["pages"][0]["buttons"][2]["state"] = true; d["pages"][0]["buttons"][2]["label"] = "x"; });
    Eq((bool?)DeckDiff.Take(A, on, "btn:3")["pages"][0]["buttons"][2]["state"], true, "toggle keeps its state (one)");
    Eq((bool?)DeckDiff.KeepStates(A, on)["pages"][0]["buttons"][2]["state"], true, "toggle keeps its state (all)");
}

// ── 되돌리기 기록 ──
{
    string dir = Path.Combine(Path.GetTempPath(), "tapdeck-test-" + Guid.NewGuid().ToString("N"));
    var h = new DeckHistory(dir); var now = A.DeepClone();
    void Edit(string label) { var n = now.DeepClone(); n["pages"][0]["buttons"][0]["label"] = label; h.Edited(now, n, "Phone"); now = n; }
    string Now() => (string)now["pages"][0]["buttons"][0]["label"];
    Ok(h.Step(now, false) == null, "nothing to undo");
    Edit("a"); Edit("b"); Edit("b"); Edit("c");
    Eq(h.List().Count, 3, "same content adds nothing");
    now = h.Step(now, false).Value.deck; Eq(Now(), "b", "undo 1"); now = h.Step(now, false).Value.deck; Eq(Now(), "a", "undo 2");
    now = h.Step(now, true).Value.deck; Eq(Now(), "b", "redo"); Edit("d"); Ok(h.NextRedo() == null, "a new edit clears redo");
    now = h.Step(now, false).Value.deck; Eq(Now(), "b", "undo after edit");
    Eq((string)h.Deck(h.List()[^1].Id)["pages"][0]["buttons"][0]["label"], "One", "oldest");
    File.WriteAllText(Path.Combine(dir, "9999999999999999999.gz"), "broken"); Ok(h.List().All(x => x != null), "broken file is skipped");
    now = h.Step(now, false).Value.deck; Eq(Now(), "a", "undo passes a broken file");
    for (int i = 0; i < 50; i++) Edit("n" + i); Ok(h.List().Count <= 40, "keeps 40");
    try { h.Deck("..\\x"); Ok(false, "id check"); } catch (ArgumentException) { Ok(true, "id check"); }
    h.Remove(); Ok(!Directory.Exists(dir), "removed");
}

// ── 흐름 ──
{
    var log = new List<string>(); var st = new Dictionary<string, string> { ["mic"] = "on" };
    async Task<string> Run(JsonNode a, CancellationToken c) { await Task.Yield(); string t = (string)a["text"] ?? (string)a["key"] + ":" + (string)a["state"]; if (t == "boom") throw new InvalidOperationException("boom"); if (t == "off") st["mic"] = "off"; lock (log) log.Add(t); return t; }
    FlowRun Go(string steps, bool step = false) { log.Clear(); return new FlowRun(Run, f => Task.FromResult(st.GetValueOrDefault((string)f?["kind"] ?? "", "none")), step).Start(J(steps).AsArray()); }
    string T(string x) => $$"""{"type":"text","text":"{{x}}"}""";
    async Task<FlowRun> End(FlowRun f) { await Task.WhenAny(f.Done, Task.Delay(8000)); return f; }
    var f1 = await End(Go($$"""[{{T("1")}},{"type":"if","from":{"kind":"mic"},"is":"on","then":[{{T("yes")}}],"else":[{{T("no")}}]},{"type":"repeat","times":3,"steps":[{{T("r")}}]},{{T("2")}}]"""));
    Eq(string.Join(",", log), "1,yes,r,r,r,2", "if + repeat"); Eq(f1.State, "ok", "ok");
    await End(Go($$"""[{"type":"repeat","from":{"kind":"mic"},"is":"on","steps":[{{T("r")}},{{T("off")}}]},{"type":"if","from":{"kind":"mic"},"then":[{{T("yes")}}],"else":[{{T("no")}}]}]"""));
    Eq(string.Join(",", log), "r,off,no", "repeat while"); st["mic"] = "on";
    await End(Go($$"""[{"type":"if","from":{"kind":"zzz"},"is":"off","then":[{{T("bad")}}]},{{T("end")}}]""")); Eq(string.Join(",", log), "end", "unknown is not 'off'");
    var f2 = Go($$"""[{"type":"wait","from":{"kind":"mic"},"is":"off","sec":10},{{T("done")}}]"""); await Task.Delay(400); Ok(f2.Alive && log.Count == 0, "waits"); st["mic"] = "off"; await End(f2); Eq(string.Join(",", log), "done", "goes on"); st["mic"] = "on";
    var f3 = await End(Go($$"""[{"type":"wait","from":{"kind":"mic"},"is":"off","sec":1},{{T("never")}}]""")); Eq(f3.State + log.Count, "bad0", "timeout stops");
    var f4 = await End(Go($$"""[{"type":"wait","from":{"kind":"mic"},"is":"off","sec":1,"fail":"go"},{{T("on")}}]""")); Eq(f4.State + string.Join(",", log), "okon", "timeout goes on");
    var f5 = await End(Go($$"""[{"type":"repeat","times":2,"steps":[{{T("a")}},{{T("boom")}}]},{{T("z")}}]""")); Eq(f5.State + f5.Message + string.Join(",", log), "badbooma", "error stops");
    var f6 = Go($$"""[{"type":"key","key":"shift","state":"down"},{"type":"delay","ms":60000}]"""); await Task.Delay(200); f6.Stop(); await End(f6); Eq(f6.State + string.Join(",", log), "stoppedshift:down,shift:up", "held keys are let go");
    var f7 = await End(Go($$"""[{{T("a")}},{"type":"stop","text":"bye"},{{T("b")}}]""")); Eq(f7.State + f7.Message + log.Count, "okbye1", "stop");
    var f8 = Go($$"""[{{T("a")}},{"type":"if","from":{"kind":"mic"},"then":[{{T("b")}}]},{{T("c")}}]""", true); await Task.Delay(100); Eq(f8.State + f8.At + log.Count, "paused00", "step: before the first");
    f8.Next(); await Task.Delay(100); Eq(f8.At + string.Join(",", log), "1a", "step: one"); f8.Next(); await Task.Delay(100); Eq(f8.At, "1.then.0", "step: into the branch"); f8.Go(); await End(f8); Eq(f8.State + string.Join(",", log), "oka,b,c", "step: the rest");
    Ok(!FlowRun.IsFlow(J($$"""{"type":"macro","steps":[{{T("a")}},{"type":"delay","ms":10}]}""")) && FlowRun.IsFlow(J($$"""{"type":"macro","steps":[{"type":"macro","steps":[{"type":"wait"}]}]}""")), "old macros stay macros");
    Ok(FlowRun.IsFlow(J("""{"type":"command","cmd":"x","wait":true}""")) && !FlowRun.IsFlow(J("""{"type":"command","cmd":"x"}""")), "command that waits");
    int runs = 0; async Task<string> Slow(JsonNode a, CancellationToken c) { runs++; await Task.Delay(20000, c); return ""; }
    var press = FlowRuns.Press("k", J("""{"type":"command","cmd":"x","wait":true}"""), Slow); await Task.Delay(200);
    Eq(FlowRuns.LastOf("k").S, "busy", "button shows busy"); await FlowRuns.Press("k", J("""{"type":"command","cmd":"x","wait":true}"""), Slow); await press; Eq(runs + FlowRuns.LastOf("k").S, "1off", "second press stops");
    try { await FlowRuns.Press("k2", J("""{"type":"command","cmd":"x","wait":true}"""), (a, c) => throw new InvalidOperationException("no")); Ok(false, "failure is told"); } catch (InvalidOperationException) { Eq(FlowRuns.LastOf("k2").S, "bad", "button shows the failure"); }
}

// ── 1.9.2: 키 이름 · 실행 준비 · 긴 매크로 ──
{
    string K(string s) { try { return string.Join(" ", PcLink.Input.Parse(s).Select(v => PcLink.Input.Name(v))); } catch (ArgumentException) { return "error"; } }
    Eq(K("ctrl+shift+esc"), "ctrl shift esc", "keys"); Eq(K("ctrl+foo"), "error", "an unknown key is told, not left out"); Eq(K("ctrl++"), "ctrl plus", "plus key"); Eq(K("+"), "plus", "plus alone"); Eq(K("ctrl + num1"), "ctrl vk97", "number pad"); Eq(K(""), "error", "empty");
    var tmp = Directory.CreateTempSubdirectory("td 한글").FullName; string exe = Path.Combine(tmp, "a b.exe"); File.WriteAllText(exe, "");
    var i = Deck.LaunchInfo(new JsonObject { ["path"] = $"\"{exe}\"", ["args"] = "--x \"Game 1\"" }); Eq(i.FileName + "|" + i.Arguments + "|" + i.WorkingDirectory, exe + "|--x \"Game 1\"|" + tmp, "quoted path, own folder");
    Eq(Deck.LaunchInfo(new JsonObject { ["path"] = $"\"{exe}\" -y" }).Arguments, "-y", "arguments behind a quoted path"); Eq(Deck.LaunchInfo(new JsonObject { ["path"] = "notepad.exe" }).FileName, "notepad.exe", "short name stays");
    foreach (var bad0 in new[] { new JsonObject { ["path"] = "  " }, new JsonObject { ["path"] = exe, ["cwd"] = @"Q:\none" } }) try { Deck.LaunchInfo(bad0); Ok(false, "bad launch"); } catch (Exception ex) when (ex is ArgumentException or DirectoryNotFoundException) { good++; }
    Directory.Delete(tmp, true);
    Eq(Deck.WebAddress("youtube.com/watch?v=1"), "https://youtube.com/watch?v=1", "address without https"); Eq(Deck.WebAddress("steam://rungameid/730") + Deck.WebAddress("discord:") + Deck.WebAddress("http://a"), "steam://rungameid/730discord:http://a", "others stay");
    Ok(FlowRun.IsFlow(J("""{"type":"macro","steps":[{"type":"text","text":"a"},{"type":"delay","ms":60000}]}""")), "a long wait can be stopped");
}

// ── 1.9.2: 깨진 덱 · 둘이 함께 고친 덱 · 안전한 파일 ──
{
    var c = DeckCheck.Clean(J("""{"columns":"6","rows":{},"rules":3,"pages":[null,5,{"id":"a","buttons":[null,{"id":"1","label":7,"action":"x"},{"id":"1","label":"dup"},{"label":"no id"}]},{"id":"a","name":null,"buttons":{}}]}"""));
    Eq((int)c["columns"], 6, "number as text"); Ok(!c.ContainsKey("rows") && !c.ContainsKey("rules"), "wrong kinds dropped"); var pg = c["pages"].AsArray(); Eq(pg.Count, 2, "only pages"); var bs = pg[0]["buttons"].AsArray(); Eq(bs.Count, 3, "only buttons");
    Ok(bs.Select(b => (string)b["id"]).Distinct().Count() == 3 && (string)pg[0]["id"] != (string)pg[1]["id"], "ids are single"); Eq((string)bs[0]["label"], "7", "label as text"); Ok(bs[0]["action"] == null && pg[1]["buttons"] is JsonArray, "shapes"); DeckDiff.Compare(c, A);
    foreach (var no in new[] { "[]", "{}", """{"pages":[]}""", """{"pages":[1]}""" }) try { DeckCheck.Clean(J(no)); Ok(false, "not a deck " + no); } catch (ArgumentException) { good++; }
    var full = J(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules.json")))["deck"]; string was = full.ToJsonString(); DeckCheck.Clean(full); Ok(full["rules"] is JsonArray && full["rulesOn"] != null && was.Length <= full.ToJsonString().Length, "a good deck keeps its fields");

    string M(JsonNode mine, JsonNode theirs, out int n) { var (d, k) = DeckCheck.Merge(A, mine, theirs); n = k; return string.Join(" ", d["pages"].AsArray().Select(p => (string)p["id"] + ":" + string.Join(",", p["buttons"].AsArray().Select(b => (string)b["label"])))) + " c" + d["columns"]; }
    var mine = Mut(d => { d["pages"][0]["buttons"][0]["label"] = "Mine"; d["columns"] = 7; });
    Eq(M(mine, Mut(d => { d["pages"][0]["buttons"][1]["label"] = "Theirs"; d["pages"][0]["buttons"].AsArray().RemoveAt(3); d["gap"] = 3; }), out int n1), "m:Mine,Theirs,Three w:Five c7", "both edits stay"); Eq(n1, 3, "counted");
    Eq(M(mine, Mut(d => { d["pages"][0]["buttons"][0]["label"] = "Theirs"; d["columns"] = 9; }), out _), "m:Mine,Two,Three,Four w:Five c7", "same button: the one saving wins");
    Eq(M(mine, Mut(d => { d["pages"].AsArray().RemoveAt(0); }), out _), "m:Mine,Two,Three,Four w:Five c7", "a page being edited is not removed");
    Eq(M(mine, Mut(d => { d["pages"].AsArray().RemoveAt(1); d["pages"].AsArray().Add(J("""{"id":"n","name":"N","buttons":[{"id":"9","label":"New"}]}""")); }), out _), "m:Mine,Two,Three,Four n:New c7", "their pages come along");
    Eq(M(Mut(d => d["pages"].AsArray().RemoveAt(1)), Mut(d => d["pages"][1]["buttons"][0]["label"] = "X"), out _), "m:One,Two,Three,Four c5", "a page I removed stays removed");
    Eq(M(A, A, out int n0) + n0, "m:One,Two,Three,Four w:Five c50", "nothing new");

    string dir = Directory.CreateTempSubdirectory("tdsafe").FullName, f = Path.Combine(dir, "x.json"); Func<string, JsonNode> P = s => JsonNode.Parse(s);
    Eq(SafeFile.Read(f, P).from, SafeFile.From.None, "no file"); SafeFile.Write(f, "{\"v\":1}"); SafeFile.Write(f, "{\"v\":2}"); Eq((int)SafeFile.Read(f, P).value["v"], 2, "last one");
    File.WriteAllBytes(f, new byte[300]); var r = SafeFile.Read(f, P); Eq(r.from + ((int)r.value["v"]).ToString(), "Backup2", "zeroed file: the second copy"); Eq(Directory.GetFiles(dir, "*.bad-*").Length, 1, "the broken one is kept");
    File.WriteAllText(f + ".bak", "nope"); Eq(SafeFile.Read(f, P).from, SafeFile.From.Lost, "both broken");
    SafeFile.Write(f, "{\"v\":3}"); SafeFile.Write(f, "{\"v\":4}"); using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None)) { r = SafeFile.Read(f, P); Eq(r.from, SafeFile.From.Locked, "held by another program"); }
    Directory.Delete(dir, true);
}

{
    Eq(NamuLabs.SupportCore.Redact("  \"obsPassword\": \"my, secret \\\"word\\\" 1\","), "  \"obsPassword\": \"[가림]\",", "whole password hidden in a bug report");
}

// ── 상태: 글자 · 파일 ──
{
    var f = J("""{"on":"\"state\": \"on\"","busy":"queued","bad":"failure"}""");
    Eq(StateWatch.Match("{\"state\": \"on\"}", f, true).S, "on", "text on"); Eq(StateWatch.Match("{}", f, true).S, "off", "text off"); Eq(StateWatch.Match("Queued failure", f, true).S, "bad", "bad first"); Eq(StateWatch.Match("QUEUED", f, true).S, "busy", "busy");
    string p = Path.GetTempFileName(); File.WriteAllText(p, new string('x', 100000) + "BUILD OK");
    Eq(StateWatch.FileState(new JsonObject { ["path"] = p, ["on"] = "build ok" }).S, "on", "end of a long file"); File.Delete(p); Eq(StateWatch.FileState(new JsonObject { ["path"] = p }).S, "off", "no file");
    Eq(StateWatch.FileState(new JsonObject { ["path"] = @"\\server\share\x" }).S, "bad", "no network paths");
}

// ── 화면 조각: 창 크기가 바뀌었을 때 ──
{
    Rectangle P(string xywh, int w, int h) { var v = xywh.Split(',').Select(int.Parse).ToArray(); return DeckPiece.Place(new JsonObject { ["x"] = v[0], ["y"] = v[1], ["w"] = v[2], ["h"] = v[3], ["ww"] = 1000, ["wh"] = 800 }, w, h); }
    Eq(P("10,20,100,50", 1000, 800), new Rectangle(10, 20, 100, 50), "same size"); Eq(P("10,20,100,50", 1400, 900), new Rectangle(10, 20, 100, 50), "top left stays");
    Eq(P("880,740,100,50", 1400, 900), new Rectangle(1280, 840, 100, 50), "bottom right follows"); Eq(P("450,20,100,50", 1400, 800), new Rectangle(650, 20, 100, 50), "middle stays in the middle");
    Eq(P("0,0,1000,800", 500, 400), new Rectangle(0, 0, 500, 400), "whole window scales"); var s = P("880,740,100,50", 60, 40); Ok(s.X >= 0 && s.Right <= 60 && s.Bottom <= 40, "stays inside a tiny window");
}

// ── 1.10: 값 넣기 ──
{
    string F(string a, string vals = null, bool ask = true) => Fill.Apply(J(a), vals == null ? null : J(vals).AsObject(), ask, () => "C&P").ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    bool Needs(Action f) { try { f(); return false; } catch (NeedValues) { return true; } } bool Bad(Action f) { try { f(); return false; } catch (NeedValues) { return false; } catch (ArgumentException) { return true; } }
    Eq(F("""{"type":"text","text":"{date} {ask:x}"}"""), """{"type":"text","text":"{date} {ask:x}"}""", "old buttons with braces stay as they are");
    Eq(F("""{"type":"text","text":"Hi {ask:x}, {묻기:y|z}!","vars":true}""", """{"x":"Kim","y":"Q"}"""), """{"type":"text","text":"Hi Kim, Q!","vars":true}""", "ask");
    Ok(Needs(() => F("""{"type":"text","text":"{ask:x}","vars":true}""")), "asks"); Ok(Needs(() => F("""{"type":"text","text":"{ask:x|d}","vars":true}""")), "asks even with a default");
    Eq((string)J(F("""{"type":"text","text":"{ask:x|d}","vars":true}""", null, false))["text"], "d", "default for those who can't ask"); Ok(Needs(() => F("""{"type":"text","text":"{ask:x}","vars":true}""", null, false)), "no default = error for old apps");
    var q = Fill.Asks(J("""{"type":"macro","steps":[{"type":"url","url":"https://a/{ask:ch|a,b}","vars":true},{"type":"if","then":[{"type":"text","text":"{ask:ch} {ask:n}","vars":true}]}]}""")); Eq(string.Join("|", q.Select(x => x.Name + ":" + x.Default + ":" + x.Choices.Count)), "ch:a:2|n::0", "asks in steps, once each");
    Eq((string)J(F("""{"type":"url","url":"https://a/?q={ask:x}","vars":true}""", """{"x":"a&b=ㄱ"}"""))["url"], "https://a/?q=a%26b%3D%E3%84%B1", "address"); Eq((string)J(F("""{"type":"url","url":"{ask:x}","vars":true}""", """{"x":"https://a/?b=c"}"""))["url"], "https://a/?b=c", "whole address");
    Eq((string)J((string)J(F("""{"type":"http","url":"https://a","body":"{\"c\":\"{ask:x}\"}","vars":true}""", """{"x":"a\"b\n\\"}"""))["body"])["c"], "a\"b\n\\", "JSON body stays valid");
    Eq((string)J(F("""{"type":"http","url":"https://a","headers":"X: {ask:x}","vars":true}""", """{"x":"1\r\nY: 2"}"""))["headers"], "X: 1 Y: 2", "no second header");
    Eq((string)J(F("""{"type":"text","text":"{clipboard}","vars":true}"""))["text"], "C&P", "clipboard"); Ok(Bad(() => F("""{"type":"command","cmd":"echo {clipboard}","vars":true}""")), "no clipboard in commands");
    foreach (var x in new[] { "a & calc", "%PATH%", "a|b", "\"", "a\nb", "^", "!x!", "(a)" }) Ok(Bad(() => Fill.Apply(J("""{"type":"command","cmd":"echo {ask:x}","vars":true}"""), new JsonObject { ["x"] = x }, true)), "command refuses " + x);
    Ok(Bad(() => Fill.Apply(J("""{"type":"launch","path":"a.exe","args":"--t \"{ask:x}\"","vars":true}"""), new JsonObject { ["x"] = "\" --evil" }, true)), "argument can't break out");
}

// ── 1.10: 타이머 · 세기 ──
{
    var now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc); Marks.Now = () => now; var fin = new List<string>(); Marks.Finished = (t, a) => fin.Add(t + "|" + a?["type"]);
    var tm = J("""{"type":"timer","sec":90,"title":"Tea","done":{"type":"sound"}}"""); string S(JsonNode a, string k = "|b") => Marks.State(a, k) is var s ? s.S + " " + s.T : "";
    Eq(S(tm), "off 1:30", "idle"); Marks.Run(tm, "|b"); now = now.AddSeconds(30); Eq(S(tm), "on 1:00", "running"); Marks.Run(tm, "|b"); now = now.AddSeconds(500); Eq(S(tm), "off 1:00", "paused"); Marks.Run(tm, "|b"); now = now.AddSeconds(59); Marks.Tick(); Eq(fin.Count, 0, "not yet"); now = now.AddSeconds(1); Marks.Tick(); Marks.Tick();
    Eq(string.Join(",", fin), "Tea|sound", "ends once, with its action"); Eq(S(tm), "done 0:00", "done"); Marks.Run(tm, "|b"); Eq(S(tm), "off 1:30", "a tap after the end = back to the start");
    Marks.Run(tm, "|b"); now = now.AddSeconds(10); Eq(S(tm, "|other"), "off 1:30", "each button its own"); Marks.Run(Marks.Reset(tm), "|b/long"); Eq(S(tm), "off 1:30", "long press = reset the same timer");
    Marks.Run(J("""{"type":"timer","op":"add","by":60,"sec":90}"""), "|b"); Eq(S(tm), "on 2:30", "add time starts it"); var (m0, k0) = Marks.Peek(tm, "|b"); Marks.Run(Marks.Reset(tm), "|b"); Marks.Put(k0, m0); Eq(S(tm), "on 2:30", "put back");
    var up = J("""{"type":"timer","up":true,"name":"Run"}"""); Marks.Run(up, "|u"); now = now.AddSeconds(3725); Eq(S(up, "|elsewhere"), "on 1:02:05", "stopwatch, shared by name");
    var ct = J("""{"type":"count","by":2}"""); Marks.Run(ct, "|c"); Marks.Run(ct, "|c"); Eq(S(ct, "|c"), "off 4", "count"); Marks.Run(Marks.Reset(ct), "|c/long"); Eq(S(ct, "|c"), "off 0", "count reset"); Marks.Run(ct, "editor|c"); Eq(S(ct, "editor|c"), "off 0", "trying out in the editor counts nothing");
    Marks.Now = () => DateTime.UtcNow;
}

// ── 1.10: 덱 파일 살펴보기 · 비밀 빼기 ──
{
    JsonObject D(string buttons) => DeckCheck.Clean(J("{\"pages\":[{\"id\":\"p\",\"name\":\"P\",\"buttons\":[" + buttons + "]}]}"));
    string Risk(string b) => string.Join(",", DeckReview.Look(D(b)).Select(x => x.risk + x.what));
    Eq(Risk("""{"label":"a","action":{"type":"hotkey","keys":"ctrl+c"}},{"action":{"type":"volume","delta":5}},{"action":{"type":"media"}}"""), "", "harmless deck");
    foreach (var b in new[] { """{"action":{"type":"hotkey","keys":"win+r"}}""", """{"action":{"type":"launch","path":"a.exe"}}""", """{"longAction":{"type":"command","cmd":"x"}}""", """{"action":{"type":"window","op":"focus","app":"a","path":"evil.exe"}}""", """{"stateFrom":{"kind":"http","url":"http://router.local/"}}""",
        """{"offAction":{"type":"macro","steps":[{"type":"if","from":{"kind":"mute"},"then":[],"else":[{"type":"repeat","steps":[{"type":"text","text":"x"}]}]}]}}""", """{"action":{"type":"timer","done":{"type":"launch","path":"b.exe"}}}""", """{"action":{"type":"wait","from":{"kind":"http","url":"http://x"}}}""", """{"action":{"type":"url","url":"steam://run/1"}}""", """{"deepAction":{"type":"launch_multi","apps":[{"path":"a"}]}}""" })
    { Ok(Risk(b).StartsWith("2"), "risky: " + b); var d = D(b); Ok(DeckReview.Defuse(d).Count == 1 && !DeckReview.Look(d).Any(x => x.risk > 1), "defused: " + b); }
    var s = D("""
    {"label":"Light","action":{"type":"http","url":"https://u:p@h/api?token=AAA&x=1","headers":"Authorization: Bearer BBB\nAccept: */*","body":"{\"api_key\":\"CCC\",\"v\":\"keep\"}"},"stateFrom":{"kind":"http","url":"http://h/?access_token=DDD","headers":"X-Api-Key: EEE"}},
    {"label":"Hook","action":{"type":"macro","steps":[{"type":"http","url":"https://discord.com/api/webhooks/123/FFF_f-f"},{"type":"repeat","from":{"kind":"http","url":"http://h?key=GGG"},"steps":[]}]}},
    {"label":"My password","action":{"type":"text","text":"HHH"}},{"label":"Run","action":{"type":"launch","path":"a","args":"--password III --name keep"}},{"label":"Hi","action":{"type":"text","text":"keep me"}}
    """); int n = DeckReview.Strip(s).Count; string o = s.ToJsonString();
    foreach (var x in new[] { "AAA", "BBB", "CCC", "DDD", "EEE", "FFF", "GGG", "HHH", "III", "u:p@" }) Ok(!o.Contains(x), "secret gone: " + x);
    Ok(o.Contains("keep me") && o.Contains("--name keep") && o.Contains("Accept: */*") && o.Contains("x=1") && n >= 9, "the rest stays " + n); Eq(DeckReview.Strip(s).Count, 0, "twice = nothing more");
}

// ── 1.10: 업데이트 파일의 주소 · PIN 증명 ──
{
    Eq(UpdateCheck.Setup("https://github.com/kgy9948/TapDeck/releases/download/v1.10.0/TapDeck-1.10.0-Setup.exe"), "TapDeck-1.10.0-Setup.exe", "our file");
    foreach (var u in new[] { "https://github.com/evil/TapDeck/releases/download/v1/TapDeck-1.0.0-Setup.exe", "http://github.com/kgy9948/TapDeck/releases/download/v1/TapDeck-1.0.0-Setup.exe", "https://github.com.evil.com/kgy9948/TapDeck/releases/download/v1/TapDeck-1.0.0-Setup.exe", "https://github.com/kgy9948/TapDeck/releases/download/v1/TapDeck-1%5C..%5C..%5Cx-Setup.exe", "https://github.com/kgy9948/TapDeck/releases/download/../TapDeck-1.0.0-Setup.exe", "https://github.com/kgy9948/TapDeck/raw/main/TapDeck-1.0.0-Setup.exe" }) Eq(UpdateCheck.Setup(u), null, "not ours: " + u);
    string f = Path.GetTempFileName(); File.WriteAllText(f, "hello"); bool threw = false; UpdateCheck.Hold(f, "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824");
    try { File.WriteAllText(f, "evil"); } catch (IOException) { threw = true; } Ok(threw, "a checked file can't be swapped"); string f2 = Path.GetTempFileName(); threw = false; try { UpdateCheck.Hold(f2, new string('0', 64)); } catch (IOException) { threw = true; } Ok(threw && !File.Exists(f2), "a wrong file is deleted"); try { File.Delete(f); } catch { }
    byte[] K(string p1, string p2, string fp1, string fp2) { var a = new Secure.Side(p1, "id"); var b = new Secure.Side(p2, "id"); var k1 = a.Key(b.Mine, true, fp1, "id"); var k2 = b.Key(a.Mine, false, fp2, "id"); return k1.SequenceEqual(k2) ? k1 : null; }
    Ok(K("123456", "123456", "f", "f") != null, "same PIN = same key"); Ok(K("123456", "123457", "f", "f") == null, "other PIN"); Ok(K("123456", "123456", "f", "g") == null, "somebody in between (other certificate)");
    var side = new Secure.Side("1", "id"); foreach (var v in new byte[] { 0, 1 }) { var z = new byte[384]; z[383] = v; Ok(side.Key(z, true, "f", "id") == null, "trivial value " + v); } Ok(side.Key(new byte[10], true, "f", "id") == null, "short value");
    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "pair-vector.txt"), Convert.ToHexString(Secure.Hash(System.Text.Encoding.UTF8.GetBytes("a"), System.Text.Encoding.UTF8.GetBytes("한글"))));
}

// ── Claude Code 알림 (ClaNotiCore.cs, PingMen 과 같은 코드) ──
{
    string dir = Path.Combine(Path.GetTempPath(), "decktests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var r = new ClaNotiNow.Core.Rules { AllDoneAlert = false, StopAlerts = false, MinSeconds = 0 }; var led = new ClaNotiNow.Core.Ledger(dir);
    try
    {
        string Log(string n, params string[] l) { string f = Path.Combine(dir, n + ".jsonl"); File.WriteAllLines(f, l); return f; }
        string User(string t) => new JsonObject { ["type"] = "user", ["cwd"] = @"C:\work\shop", ["timestamp"] = "2027-01-02T00:00:00Z", ["message"] = new JsonObject { ["content"] = t } }.ToJsonString();
        string Says(string t) => new JsonObject { ["type"] = "assistant", ["timestamp"] = "2027-01-02T00:05:00Z", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = t }) } }.ToJsonString();
        ClaNotiNow.Core.HookInput H(string ev, string sid, string path, string more = "") => ClaNotiNow.Core.HookInput.Parse("{\"hook_event_name\":\"" + ev + "\",\"session_id\":\"" + sid + "\",\"cwd\":\"C:\\\\work\\\\shop\",\"transcript_path\":" + System.Text.Json.JsonSerializer.Serialize(path) + more + "}");
        List<ClaNotiNow.Core.Alert> Do(ClaNotiNow.Core.HookInput h, ClaNotiNow.Core.Tracker t) => ClaNotiNow.Core.Composer.OnHook(h, r, t, led);
        ClaNotiNow.Core.Tracker New(string n) => new(Path.Combine(dir, n));
        string a = Log("a", User("go"), Says("Fixed the cart.")), b = Log("b", User("go"), Says("working"));

        var t1 = New("s1"); Do(H("UserPromptSubmit", "a", a), t1); Do(H("UserPromptSubmit", "b", b), t1); Eq(Do(H("Stop", "a", a), t1).Count, 0, "waits for the other session"); Ok(ClaNotiNow.Core.Composer.Waiting(r, t1) == null, "still working");
        // b 를 Esc 로 멈춤: 후크는 오지 않고 기록에만 남는다
        File.AppendAllLines(b, new[] { User("[Request interrupted by user]") }); File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddSeconds(5)); var late = ClaNotiNow.Core.Composer.Waiting(r, t1); Ok(late?.Body == "Fixed the cart.", "interrupted session no longer holds the alert back: " + late?.Body); Ok(ClaNotiNow.Core.Composer.Waiting(r, t1) == null, "told once");
        var t2 = New("s2"); Do(H("UserPromptSubmit", "a", a), t2); Do(H("UserPromptSubmit", "c", Log("c", User("go"))), t2); Do(H("Stop", "a", a), t2); File.AppendAllLines(Path.Combine(dir, "c.jsonl"), new[] { """{"type":"assistant","isApiErrorMessage":true,"message":{"content":[{"type":"text","text":"API Error"}]}}""" }); File.SetLastWriteTimeUtc(Path.Combine(dir, "c.jsonl"), DateTime.UtcNow.AddSeconds(5)); Ok(ClaNotiNow.Core.Composer.Waiting(r, t2) != null, "session ended by an error");
        var t3 = New("s3"); Do(H("UserPromptSubmit", "a", a), t3); string d3 = Log("d", User("go")); Do(H("UserPromptSubmit", "d", d3), t3); Eq(Do(H("Stop", "a", a), t3).Count, 0, "waits"); Eq(Do(H("SessionEnd", "d", d3), t3).Count, 1, "closing the last session tells what was waiting");
        var t4 = New("s4"); Do(H("UserPromptSubmit", "a", a), t4); Eq(Do(H("Stop", "a", a, ",\"background_tasks\":[{\"agent_type\":\"x\",\"status\":\"running\"}]"), t4).Count, 0, "agents still working"); Eq(Do(H("Stop", "a", a), t4).Count, 1, "told when they are through");

        // 이상한 것 · 긴 것 · 숨은 글자
        string odd = Log("odd", new string('[', 100000), "{\"type\":5,\"message\":\"x\"}", "{\"type\":\"user\",\"isMeta\":\"yes\",\"message\":[1]}", User("go"), Says(new string('b', 300000) + "\n" + new string('[', 40000) + "\n\u202egnp.exe\u202c really?")); var sw = System.Diagnostics.Stopwatch.StartNew();
        var q = Do(H("Stop", "o", odd), New("s5")).Single(); ClaNotiNow.Core.Composer.Tidy(q); Eq(q.Kind, "ask", "question at the end of a long answer"); Ok(q.ToJson().Length < 20000, "short enough for a notification: " + q.ToJson().Length); Ok(!q.ToJson().Contains('\u202e') && !q.ToJson().Contains("202e"), "no hidden letters"); Ok(sw.ElapsedMilliseconds < 5000, "not slow: " + sw.ElapsedMilliseconds);
        var tool = Do(H("PreToolUse", "x", a, ",\"tool_name\":\"AskUserQuestion\",\"tool_input\":{\"questions\":[{\"question\":5,\"options\":[{\"label\":{}}]},{\"question\":\"Which?\"}]}"), New("s6")).Single(); Eq(tool.Ask, "Which?", "odd question tool");
        try { ClaNotiNow.Core.HookInput.Parse(new string('[', 200000)); Ok(false, "nested"); } catch (Exception) { Ok(true, "nested"); }
        // 큰 기록을 통째로 올리지 않는다
        string big = Path.Combine(dir, "big.jsonl"); using (var w = new StreamWriter(big)) { string fill = Says(new string('x', 20000)); for (int i = 0; i < 4000; i++) w.WriteLine(fill); w.WriteLine(User("go")); w.WriteLine(Says("Big one done.")); }
        long m0 = GC.GetAllocatedBytesForCurrentThread(); var info = ClaNotiNow.Core.Transcript.Read(big); long used = GC.GetAllocatedBytesForCurrentThread() - m0; Eq(info.LastText, "Big one done.", "80 MB transcript"); Ok(used < 8 << 20, "memory " + used / 1024 + " KB");

        foreach (var (p, ok) in new[] { (@"C:\Users\me\.claude\projects\x\a.jsonl", true), ("C:/x/a.jsonl", true), (@"\\server\share\a.jsonl", false), (@"\\?\C:\a.jsonl", false), (@"C:\a.txt", false), ("a.jsonl", false), (@"C:\a.jsonl:x.jsonl", false), (null, false) }) Eq(ClaNotiNowLab.LocalTranscript(p), ok, "transcript " + p);
        ClaNotiNow.Core.Say.En = true; try { Eq(Do(H("Stop", "a", a), New("s7")).Single().Title, "✅ Done · shop", "English"); } finally { ClaNotiNow.Core.Say.En = false; }
        Eq(PcLink.Extras.SafeName("photo\u202egpj.exe"), "photogpj.exe", "hidden letters in a file name");

        // 후크 설치: 이상한 항목이 섞인 설정도 그대로 두고 더하기 · 빼기
        string st = Path.Combine(dir, "settings.json"); Environment.SetEnvironmentVariable("CLANOTINOW_CLAUDE_SETTINGS", st); File.WriteAllText(st, """{"model":"x","hooks":{"Stop":[{"hooks":[{"type":"command","command":"mine"}]},7,{"hooks":[{"command":5}]}]}}""");
        ClaNotiNow.HookSetup.Install("curl deck-claude", "deck-claude", "curl deck-claude s"); Eq(ClaNotiNow.HookSetup.Installed("deck-claude"), 5, "hooks"); Eq(ClaNotiNow.HookSetup.StatusLine("deck-claude"), "ours", "status line"); ClaNotiNow.HookSetup.Uninstall("deck-claude"); var left = J(File.ReadAllText(st)); Eq(left["hooks"]["Stop"].AsArray().Count, 3, "others stay"); Ok(left["statusLine"] == null && (string)left["model"] == "x" && left["hooks"].AsObject().Count == 1, "clean again");
    }
    finally { Environment.SetEnvironmentVariable("CLANOTINOW_CLAUDE_SETTINGS", null); Directory.Delete(dir, true); }
}

// ── FFmpeg 은 확인 값이 맞을 때만 ──
{
    string dir = Path.Combine(Path.GetTempPath(), "decktests-" + Guid.NewGuid().ToString("N")), exe = Path.Combine(dir, "ffmpeg.exe"); Directory.CreateDirectory(dir); File.WriteAllText(exe, "old");
    var m = new MemoryStream(); using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true)) foreach (var n in new[] { "b/bin/ffmpeg.exe", "../../evil.exe" }) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("new");
    string sum = new string('a', 64), real = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(m.ToArray())); int asked = 0;
    FfmpegSetup.NetForTest = () => new Net(u => u.EndsWith(".sha256") ? System.Text.Encoding.UTF8.GetBytes(new string('b', 64) + "  other.zip\n" + sum + "  ffmpeg-master-latest-win64-gpl.zip\n") : asked++ >= 0 ? m.ToArray() : null);
    async Task<string> Get() { try { await FfmpegSetup.Download(null, dir); return "ok"; } catch (IOException ex) { return ex.Message; } }
    try
    {
        Ok((await Get()).Contains("올라온 것과 달라"), "wrong sum"); Eq(asked, 2, "tried once more"); Eq(File.ReadAllText(exe), "old", "old one stays"); sum = ""; Ok((await Get()).Contains("확인할 값"), "no sum"); Eq(asked, 2, "not even downloaded");
        sum = real; Eq(await Get(), "ok", "right sum"); Eq(File.ReadAllText(exe), "new", "replaced"); Eq(Directory.GetFileSystemEntries(dir).Length, 1, "nothing left behind");
    }
    finally { FfmpegSetup.NetForTest = null; Directory.Delete(dir, true); }
}

Console.WriteLine($"{good} ok, {bad} failed");
return bad == 0 ? 0 : 1;

sealed class Net(Func<string, byte[]> give) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct) => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(give(q.RequestUri.ToString())) });
}
