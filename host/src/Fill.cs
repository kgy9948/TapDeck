using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcLink;

/// <summary>누를 때 값을 물어야 하는 버튼인데 값이 오지 않음. 폰은 이것을 받아 묻는 창을 띄우고 다시 보낸다</summary>
public sealed class NeedValues(List<Fill.Ask> asks) : ArgumentException("이 버튼은 누를 때 값을 물어봅니다: " + string.Join(", ", asks.Select(a => a.Name)) + ". 폰/태블릿의 TapDeck 1.10 이상이나 PC 의 서브 모니터에서 누르세요")
{
    public readonly List<Fill.Ask> Asks = asks;
}

/// <summary>
/// 값 넣기 (동작의 vars 를 켰을 때만): 글자 · 주소 · 인수 안의 자리를 누를 때의 값으로 바꾼다.
///   {묻기:이름} · {묻기:이름|기본값} · {묻기:이름|하나,둘,셋} · {날짜} · {시각} · {클립보드} · {세기:이름}     (영어: {ask:…} {date} {time} {clipboard} {count:…})
/// 주소에 들어가는 값은 주소에 맞게, JSON 에 들어가는 값은 JSON 글자로 바꾼다. 명령줄에는 명령을 더 이어 붙일 수 있는 글자를 받지 않는다
/// </summary>
public static class Fill
{
    public sealed record Ask(string Name, string Default, List<string> Choices);
    static readonly Regex Slot = new(@"\{(묻기|ask|날짜|date|시각|time|클립보드|clipboard|세기|count)(?::([^{}|]*))?(?:\|([^{}]*))?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>동작마다 값을 넣을 수 있는 칸</summary>
    static readonly Dictionary<string, string[]> Keys = new()
    {
        ["text"] = new[] { "text" }, ["clipboard_text"] = new[] { "text" }, ["url"] = new[] { "url" }, ["http"] = new[] { "url", "body", "headers" }, ["launch"] = new[] { "args" }, ["command"] = new[] { "cmd" }, ["obs"] = new[] { "scene", "input", "source" },
    };
    public static bool Can(string type) => Keys.ContainsKey(type ?? "");
    static bool On(JsonObject a) => a["vars"]?.ToString() is "true" or "True";
    static string Word(Match m) => m.Groups[1].Value.ToLowerInvariant() switch { "묻기" => "ask", "날짜" => "date", "시각" => "time", "클립보드" => "clipboard", "세기" => "count", var x => x };

    static IEnumerable<JsonObject> Walk(JsonNode n)
    {
        if (n is not JsonObject a) yield break;
        yield return a;
        foreach (var k in new[] { "steps", "then", "else" }) if (a[k] is JsonArray l) foreach (var s in l) foreach (var x in Walk(s)) yield return x;
    }

    /// <summary>이 동작(안쪽 단계까지)이 물어볼 값들. 같은 이름은 한 번만</summary>
    public static List<Ask> Asks(JsonNode action)
    {
        var l = new List<Ask>();
        foreach (var a in Walk(action)) if (On(a) && Keys.TryGetValue(a["type"]?.ToString() ?? "", out var keys))
            foreach (var k in keys) foreach (Match m in Slot.Matches(a[k]?.ToString() ?? "")) if (Word(m) == "ask")
            {
                string name = m.Groups[2].Value.Trim(); if (name.Length == 0) name = "값"; if (l.Any(x => x.Name == name)) continue;
                var c = m.Groups[3].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                l.Add(new(name, m.Groups[3].Success ? c.Count > 1 ? c[0] : m.Groups[3].Value : null, c.Count > 1 ? c : new()));
            }
        return l;
    }

    /// <summary>값을 넣은 새 동작. values = 물어본 답. 답이 없고 묻지 못하는 쪽(canAsk=false: 시계 · 예전 앱)이면 기본값을 쓰고, 기본값도 없으면 NeedValues</summary>
    public static JsonNode Apply(JsonNode action, JsonObject values, bool canAsk, Func<string> clipboard = null)
    {
        if (action == null || !Walk(action).Any(On)) return action;
        var asks = Asks(action); var got = new Dictionary<string, string>();
        foreach (var q in asks)
        {
            if (values?[q.Name] is { } v) { string s = v.ToString(); got[q.Name] = s.Length > 4000 ? s[..4000] : s; }
            else if (!canAsk && q.Default != null) got[q.Name] = q.Default;
            else throw new NeedValues(asks);
        }
        var r = action.DeepClone(); string clip = null;
        foreach (var a in Walk(r)) if (On(a) && Keys.TryGetValue(a["type"]?.ToString() ?? "", out var keys))
        {
            string type = a["type"].ToString();
            foreach (var k in keys)
            {
                if (a[k] is not { } f) continue; string text = f.ToString();
                bool json = k == "body" && text.TrimStart() is ['{', ..] or ['[', ..];
                a[k] = Slot.Replace(text, m =>
                {
                    string w = Word(m), v = w switch
                    {
                        "date" => DateTime.Now.ToString("yyyy-MM-dd"), "time" => DateTime.Now.ToString("HH:mm"),
                        "count" => Marks.State(new JsonObject { ["type"] = "count", ["name"] = m.Groups[2].Value }, null).T,
                        "clipboard" => type is "command" or "launch" ? throw new ArgumentException("명령과 프로그램 인수에는 클립보드를 넣을 수 없습니다 (복사한 글이 그대로 실행될 수 있음)") : clip ??= (clipboard ?? Clip)(),
                        _ => got[m.Groups[2].Value.Trim() is { Length: > 0 } n ? n : "값"]
                    };
                    if (w is not ("ask" or "clipboard")) return v;
                    if (type == "command" && v.IndexOfAny(new[] { '&', '|', '<', '>', '^', '%', '!', '"', '(', ')', '\r', '\n', '`', '\0' }) >= 0) throw new ArgumentException("명령에 넣을 수 없는 글자가 있습니다: & | < > ^ % ! \" ( )");
                    if (type == "launch" && v.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new ArgumentException("프로그램 인수에 넣을 수 없는 글자가 있습니다: 따옴표 · 줄 바꿈");
                    if (k == "url") return m.Index == 0 && w == "ask" ? v : Uri.EscapeDataString(v);   // 맨 앞이면 주소 전체
                    if (k == "headers") return v.Replace("\r", "").Replace("\n", " ");
                    return json ? System.Text.Json.JsonEncodedText.Encode(v, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : v;
                });
            }
        }
        return r;
    }

    static string Clip()
    {
        if (DevDry.On) return "dry clipboard";
        string s = ""; var t = new Thread(() => { for (int i = 0; i < 5; i++) try { s = Clipboard.GetText(); return; } catch { Thread.Sleep(40); } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(1000);
        return s.Length > 20000 ? s[..20000] : s;
    }
}
