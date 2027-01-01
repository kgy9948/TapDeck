package com.pclink.companion.wear

import okhttp3.ResponseBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException

/**
 * 밖에서 온 글을 믿기 전에 보는 곳 (같은 Wi-Fi 의 다른 기기 · 받은 덱 파일 · 릴리스 정보). Android 에 기대지 않아 단위 시험이 된다.
 * 괄호가 아주 깊게 겹친 JSON 은 org.json 이 깊이 들어가다 스택이 넘쳐 앱이 꺼지고, 끝없이 긴 답은 메모리를 채운다.
 */
object Safe {
    const val SMALL = 256L * 1024
    const val LARGE = 64L * 1024 * 1024

    fun shallow(s: String, max: Int = 120): Boolean {
        var d = 0; var str = false; var i = 0
        while (i < s.length) {
            val c = s[i]
            if (str) { if (c == '\\') i++ else if (c == '"') str = false }
            else when (c) { '"' -> str = true; '[', '{' -> if (++d > max) return false; ']', '}' -> d-- }
            i++
        }
        return true
    }
    fun obj(s: String): JSONObject { if (!shallow(s)) throw IOException(t("답이 올바르지 않습니다", "The answer is not valid")); return JSONObject(s) }
    fun arr(s: String): JSONArray { if (!shallow(s)) throw IOException(t("답이 올바르지 않습니다", "The answer is not valid")); return JSONArray(s) }

    /** 답의 글. max 바이트를 넘으면 읽지 않는다 */
    fun text(b: ResponseBody?, max: Long = LARGE): String {
        val src = b?.source() ?: return ""
        if (src.request(max + 1)) throw IOException(t("답이 너무 깁니다", "The answer is too long"))
        return src.buffer.readString(Charsets.UTF_8).removePrefix("\uFEFF")
    }

    /** 보이지 않는 글자를 뺌 (줄바꿈은 둠). 글의 방향을 뒤집는 글자가 섞이면 이름이나 알림이 다른 말로 보일 수 있다 */
    fun clean(s: String, max: Int = 4000): String = (if (s.none(::hidden)) s else s.filterNot(::hidden)).let { if (it.length > max) it.take(max - 1) + "…" else it }
    private fun hidden(c: Char) = (c < ' ' && c != '\n') || c in '\u007f'..'\u009f' || c in '\u202a'..'\u202e' || c in '\u2066'..'\u2069' || c == '\u200e' || c == '\u200f' || c == '\u061c' || c == '\ufeff' || c == '\u2028' || c == '\u2029'
}
