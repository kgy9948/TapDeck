using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcLink;

/// <summary>
/// 덱 파일을 들이기 전에 무엇을 하는 덱인지 읽어 준다 (프로그램 실행 · 명령 · 글자 입력 · 웹 주소 …), 위험할 수 있는 동작만 빼기, 남에게 줄 때 비밀(토큰 · 암호) 빼기, 버튼 찾기
/// </summary>
public static class DeckReview
{
    /// <summary>risk: 2 = 프로그램을 켜거나 글자를 치거나 밖으로 보냄 · 1 = 알아 둘 것</summary>
    public sealed record Item(int risk, string page, string label, string what, string detail);

    static readonly string[] Parts = { "action", "longAction", "doubleAction", "tripleAction", "deepAction", "offAction", "left", "right", "press" };
    static string S(JsonNode n, string k) => (n as JsonObject)?[k]?.ToString() ?? "";

    public static IEnumerable<(JsonObject page, JsonObject b)> Buttons(JsonNode d) => (d["pages"] as JsonArray ?? new()).OfType<JsonObject>().SelectMany(p => (p["buttons"] as JsonArray ?? new()).OfType<JsonObject>().Where(b => S(b, "kind") != "empty").Select(b => (p, b)));
    static IEnumerable<JsonObject> Walk(JsonNode n)
    {
        if (n is not JsonObject a) yield break;
        yield return a;
        foreach (var k in new[] { "steps", "then", "else" }) if (a[k] is JsonArray l) foreach (var s in l) foreach (var x in Walk(s)) yield return x;
        if (a["done"] is JsonObject t) foreach (var x in Walk(t)) yield return x;
    }
    static IEnumerable<JsonObject> Actions(JsonObject b) => Parts.Where(k => b[k] is JsonObject).SelectMany(k => Walk(b[k]));

    static (int risk, string what, string detail) Judge(JsonObject a) => S(a, "type") switch
    {
        "launch" => (2, "프로그램 실행", (S(a, "path") + " " + S(a, "args")).Trim()),
        "launch_multi" => (2, "프로그램 실행", string.Join("\n", (a["apps"] as JsonArray ?? new()).Select(x => (S(x, "path") + " " + S(x, "args")).Trim()))),
        "command" => (2, "명령 실행", S(a, "cmd")),
        "text" => (2, "글자 입력", S(a, "text")),
        "http" => (2, "웹 요청", (S(a, "method") + " " + S(a, "url")).Trim()),
        "url" => (Uri.TryCreate(Deck.WebAddress(S(a, "url")), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? 1 : 2, "웹 주소 열기", S(a, "url")),
        "window" when S(a, "op") is "" or "focus" && S(a, "path").Length > 0 => (2, "프로그램 실행", S(a, "path")),
        "window" when S(a, "op") == "close" => (1, "창 닫기", S(a, "app")),
        "power" when S(a, "action") is "shutdown" or "restart" or "hibernate" or "sleep" => (1, "전원", S(a, "action")),
        "hotkey" when Run(S(a, "keys")) => (2, "실행 창 · 시스템 단축키", S(a, "keys")),
        "now" => (1, "Now 앱", S(a, "app") + " " + S(a, "op")),
        "clipboard_text" => (1, "클립보드에 글자 넣기", S(a, "text")),
        "wait" or "if" or "repeat" when Web(a["from"]) is { } w => (2, "웹 요청", w),
        _ => (0, null, null)
    };
    /// <summary>실행 창 · 관리 메뉴처럼 다음에 치는 글자가 명령이 되는 단축키</summary>
    static bool Run(string keys) { var k = keys.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); return k.Any(x => x is "win" or "lwin" or "rwin" or "windows") && k.Any(x => x is "r" or "x" or "s" or "q" || x is "win" && k.Length == 1); }
    static string Web(JsonNode from) => S(from, "kind") == "http" ? S(from, "url") : null;

    /// <summary>이 덱이 PC 에서 하는 일 가운데 알아 둘 것들 (위험한 것부터)</summary>
    public static List<Item> Look(JsonNode d)
    {
        var l = new List<Item>();
        foreach (var (p, b) in Buttons(d))
        {
            string page = S(p, "name"), label = S(b, "label");
            void Add(int risk, string what, string detail) { if (risk > 0) { detail = detail.Length > 300 ? detail[..300] + "…" : detail; if (!l.Any(x => x.page == page && x.label == label && x.what == what && x.detail == detail)) l.Add(new(risk, page, label, what, detail)); } }
            foreach (var a in Actions(b)) { var (r, w, t) = Judge(a); Add(r, w, t ?? ""); }
            if (Web(b["stateFrom"]) is { } u) Add(2, "누르지 않아도 웹 주소를 확인", u);
            if (S(b["stateFrom"], "kind") == "file") Add(1, "PC 의 파일을 확인", S(b["stateFrom"], "path"));
        }
        return l.OrderByDescending(x => x.risk).Take(300).ToList();
    }

    /// <summary>위험할 수 있는 동작만 빼고 모양은 남긴다. 돌려주는 값: 뺀 버튼 이름</summary>
    public static List<string> Defuse(JsonNode d)
    {
        var l = new List<string>();
        foreach (var (_, b) in Buttons(d))
        {
            bool any = false;
            foreach (var k in Parts) if (b[k] is JsonObject a && Walk(a).Any(x => Judge(x).risk >= 2)) { b.Remove(k); any = true; }
            if (Web(b["stateFrom"]) != null) { b.Remove("stateFrom"); any = true; }
            if (any) l.Add(S(b, "label"));
        }
        return l;
    }

    static readonly Regex SecretName = new(@"authorization|token|secret|api[-_ ]?key|apikey|password|passwd|\bpwd\b|cookie|credential|x-[\w-]*(key|auth)|비밀번호|암호|비번|\bpin\b", RegexOptions.IgnoreCase);
    static readonly Regex UrlSecret = new(@"(?<=[?&]([\w-]*(token|secret|key|password|passwd|pwd|auth|sig|signature)[\w-]*)=)[^&#\s]+", RegexOptions.IgnoreCase);
    static readonly Regex Hook = new(@"(?<=/api/webhooks/\d+/)[\w-]+|(?<=hooks\.slack\.com/services/)[\w/]+|(?<=maker\.ifttt\.com/trigger/[^/]+/(json/)?with/key/)[\w-]+|(?<=/api/webhook/)[\w-]+", RegexOptions.IgnoreCase);
    static readonly Regex JsonSecret = new("(?<=\"[\\w-]*(token|secret|key|password|passwd|pwd)[\\w-]*\"\\s*:\\s*\")(?:[^\"\\\\]|\\\\.)+", RegexOptions.IgnoreCase);
    static readonly Regex ArgSecret = new(@"(?<=--?[\w-]*(token|secret|key|password|passwd|pwd)[\w-]*[= ]\s*)(""[^""]*""|\S+)", RegexOptions.IgnoreCase);
    public const string Blank = "***";

    /// <summary>비밀로 보이는 값(요청 머리글의 토큰 · 주소의 열쇠 · 웹훅 · 이름에 암호가 들어간 버튼의 글자)을 *** 로. 돌려주는 값: 지운 자리 (버튼 이름)</summary>
    public static List<string> Strip(JsonNode d)
    {
        var l = new List<string>();
        foreach (var (_, b) in Buttons(d))
        {
            string label = S(b, "label");
            void Re(JsonObject o, string k, Func<string, string> f) { string v = S(o, k); if (v.Length == 0) return; string n = f(v); if (n != v) { o[k] = n; l.Add(label); } }
            string Url(string v) { v = UrlSecret.Replace(v, Blank); v = Hook.Replace(v, Blank); return Regex.Replace(v, @"(?<=://)[^/@\s]+:[^/@\s]+(?=@)", Blank + ":" + Blank); }
            string Heads(string v) => string.Join("\n", v.Split('\n').Select(x => { int i = x.IndexOf(':'); return i > 0 && SecretName.IsMatch(x[..i]) && x[(i + 1)..].Trim().Length > 0 && x[(i + 1)..].Trim() != Blank ? x[..(i + 1)] + " " + Blank : x; }));
            void Web(JsonObject o) { Re(o, "url", Url); Re(o, "headers", Heads); Re(o, "body", v => JsonSecret.Replace(UrlSecret.Replace(v, Blank), Blank)); }
            foreach (var a in Actions(b))
            {
                Web(a); Re(a, "args", v => ArgSecret.Replace(v, Blank)); Re(a, "cmd", v => ArgSecret.Replace(v, Blank));
                if (a["apps"] is JsonArray apps) foreach (var x in apps.OfType<JsonObject>()) Re(x, "args", v => ArgSecret.Replace(v, Blank));
                if (S(a, "type") is "text" or "clipboard_text" && SecretName.IsMatch(label)) Re(a, "text", v => v == Blank ? v : Blank);
                if (a["from"] is JsonObject f) Web(f);
            }
            if (b["stateFrom"] is JsonObject s) Web(s);
        }
        return l;
    }

    /// <summary>모든 프리셋에서 버튼 찾기: 이름 · 페이지 · 하는 일</summary>
    public static IEnumerable<object> Find(string q)
    {
        var words = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries); if (words.Length == 0) return Array.Empty<object>();
        var l = new List<object>();
        foreach (var n in DeckStore.Names())
        {
            JsonNode d; try { d = JsonNode.Parse(DeckStore.Get(n).Json); } catch { continue; }
            foreach (var (p, b) in Buttons(d)) if (Hit(p, b, words)) l.Add(new { profile = n, preset = I18n.T(DeckStore.Label(n)), pageId = S(p, "id"), page = S(p, "name"), id = S(b, "id"), label = S(b, "label"), icon = S(b, "icon"), color = S(b, "color"), what = What(b) });
        }
        return l.Take(60);
    }
    public static string What(JsonObject b) => S(b, "kind") switch { "folder" => I18n.T("폴더"), "slider" => I18n.T("슬라이더"), "dial" => I18n.T("회전 다이얼"), _ => b["action"] is JsonObject a ? I18n.T(DeckEditor.Summary(a)) : "" };
    internal static bool Hit(JsonObject p, JsonObject b, string[] words) { string t = S(p, "name") + "\n" + S(b, "label") + "\n" + S(b, "onLabel") + "\n" + What(b); return words.All(w => t.Contains(w, StringComparison.CurrentCultureIgnoreCase)); }
}
