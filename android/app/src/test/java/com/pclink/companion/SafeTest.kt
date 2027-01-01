package com.pclink.companion

import com.pclink.companion.net.Safe
import com.pclink.companion.ui.ClaNotiNowLab
import okhttp3.ResponseBody.Companion.toResponseBody
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SafeTest {
    private fun fails(f: () -> Unit) = try { f(); false } catch (_: java.io.IOException) { true }

    @Test fun nested() {
        assertTrue(fails { Safe.obj("{\"a\":" + "[".repeat(200_000)) }); assertTrue(fails { Safe.arr("[".repeat(200_000)) })
        assertEquals(1, Safe.obj("{\"a\":1,\"b\":\"[[[[\\\"[[[[\"}").getInt("a"))
        assertEquals(2, Safe.arr("[" + (1..500).joinToString(",") { "{\"x\":[1]}" } + "]").getJSONObject(0).length() + 1)
        var deep = "1"; repeat(100) { deep = "{\"steps\":$deep}" }; assertTrue(Safe.shallow(deep))
    }

    @Test fun size() {
        assertEquals("가나", Safe.text("\uFEFF가나".toResponseBody(null))); assertEquals("", Safe.text(null))
        assertTrue(fails { Safe.text("x".repeat(2000).toResponseBody(null), 1999) }); assertEquals(2000, Safe.text("x".repeat(2000).toResponseBody(null), 2000).length)
    }

    @Test fun hidden() {
        assertEquals("gpj.exe", Safe.clean("\u202egpj.exe\u202c")); assertEquals("a\nb 👨‍👩‍👧", Safe.clean("a\nb\u0007 👨‍👩‍👧")); assertEquals(10, Safe.clean("x".repeat(50), 10).length)
    }

    private fun answer(last: Long, vararg ids: Long) = JSONObject("{\"last\":$last,\"items\":[" + ids.joinToString(",") { "{\"id\":$it,\"alert\":{\"title\":\"t$it\"}}" } + "]}")
    @Test fun missedAlerts() {
        val (a, x) = ClaNotiNowLab.pick(answer(5, 3, 4, 5), -1); assertTrue(a.isEmpty()); assertEquals(5L, x)          // 처음: 쌓인 것은 띄우지 않음
        val (b, y) = ClaNotiNowLab.pick(answer(8, 8, 6, 7, 7), 5); assertEquals(listOf(6L, 7L, 8L), b.map { it.first }); assertEquals(8L, y)   // 끊긴 동안의 것, 순서대로, 한 번씩
        assertTrue(ClaNotiNowLab.pick(answer(8, 6, 7, 8), 8).first.isEmpty())                                           // 다시 보낸 것
        assertEquals(10, ClaNotiNowLab.pick(answer(40, *(1L..40L).toList().toLongArray()), 0).first.size)
        assertEquals(3L, ClaNotiNowLab.pick(answer(3, 1, 2, 3), 99).second)                                             // PC 쪽 번호가 되돌아감
        assertTrue(ClaNotiNowLab.pick(JSONObject("{\"last\":9,\"items\":[7,null,{\"id\":9}]}"), 5).first.isEmpty())
    }
}
