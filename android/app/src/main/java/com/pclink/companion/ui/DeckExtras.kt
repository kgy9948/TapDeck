package com.pclink.companion.ui

import android.content.Context
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.pclink.companion.net.ApiException
import com.pclink.companion.net.PcClient
import com.pclink.companion.net.VersionMatch
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject

/** 1.10 의 덱 기능: 누를 때 묻기 · 방금 누른 것 되돌리기와 누름 기록 · 버튼 찾기 · 덱 파일 살펴보기 · 타이머와 세기 */
const val NEED_PC_110 = "PC 의 TapDeck 을 1.10 이상으로 업데이트하면 쓸 수 있습니다"

object DeckPrefs {
    private lateinit var p: android.content.SharedPreferences
    /** 누른 뒤 '되돌리기' 보이기 */
    var undo by mutableStateOf(true)
    fun init(ctx: Context) { p = ctx.getSharedPreferences("deck", Context.MODE_PRIVATE); undo = p.getBoolean("undoChip", true) }
    fun save() { p.edit().putBoolean("undoChip", undo).apply() }
}

/** 타이머 · 세기 버튼인지 (누르는 동작이 timer · count) */
fun isMark(a: JSONObject?) = a?.optString("type").let { it == "timer" || it == "count" }
/** 상태 그림을 따로 정하지 않은 타이머 · 세기 버튼: PC 에 물어볼 값 */
fun markFrom(b: JSONObject): JSONObject? { val a = b.optJSONObject("action"); return if (b.has("stateFrom") || !isMark(a)) null else JSONObject(a!!.toString()).put("kind", a.optString("type")) }
fun clockText(sec: Int) = if (sec >= 3600) "%d:%02d:%02d".format(sec / 3600, sec / 60 % 60, sec % 60) else "%d:%02d".format(sec / 60, sec % 60)
/** PC 에 묻기 전에 보일 글자 */
fun markIdle(a: JSONObject) = if (a.optString("type") == "count") a.optInt("from", 0).toString() else if (a.optBoolean("up")) "0:00" else clockText(a.optInt("sec", 300).coerceIn(1, 86400))

/** 값 넣기(vars)를 켠 단계가 있는지 */
fun usesVars(a: JSONObject?): Boolean = a != null && (a.optBoolean("vars") || listOf("steps", "then", "else").any { k -> a.optJSONArray(k)?.objects()?.any { usesVars(it) } == true })
/** 값을 넣을 수 있는 동작 */
val VarTypes = setOf("text", "url", "http", "launch", "command", "obs", "clipboard_text")

/** 낮은 화면에서는 목록이 보이게 창을 넓게 */
@Composable
private fun wide() = if (isShort()) Modifier.fillMaxWidth(0.94f) else Modifier
@Composable
private fun wideProps() = androidx.compose.ui.window.DialogProperties(usePlatformDefaultWidth = !isShort())

/** 낮은 화면(폰 가로)에서는 화상 키보드 위의 좁은 자리에 맞게: 제목 없이 위에 붙이고 단추는 오른쪽에. 나머지는 보통 창 */
@Composable
private fun AskBox(title: String, onDismiss: () -> Unit, buttons: @Composable () -> Unit, content: @Composable () -> Unit) {
    if (!isShort()) { AlertDialog(onDismissRequest = onDismiss, title = { Text(title) }, confirmButton = { Row { buttons() } }, text = { content() }); return }
    androidx.compose.ui.window.Dialog(onDismissRequest = onDismiss, properties = androidx.compose.ui.window.DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Box(Modifier.fillMaxSize().clickable(interactionSource = remember { androidx.compose.foundation.interaction.MutableInteractionSource() }, indication = null, onClick = onDismiss).safeDrawingPadding().padding(8.dp), contentAlignment = Alignment.TopCenter) {
            Surface(shape = RoundedCornerShape(20.dp), color = Surface1, modifier = Modifier.fillMaxWidth(0.86f).clickable(enabled = false) {}) {
                Row(Modifier.padding(12.dp), verticalAlignment = Alignment.Top) { Box(Modifier.weight(1f)) { content() }; Spacer(Modifier.width(10.dp)); Column(horizontalAlignment = Alignment.End) { buttons() } }
            }
        }
    }
}

// ───────── 누를 때 묻기 ─────────

/** PC 가 '값이 필요하다'(428)고 답하면 어느 화면에서든 묻는 창을 띄우고 답을 돌려준다 */
object DeckAsk {
    class Q(val asks: List<JSONObject>, val done: CompletableDeferred<JSONObject?>)
    var open by mutableStateOf<Q?>(null)
    class Cancelled : Exception()
    /** send(값) 을 부르고, 물어볼 것이 있으면 물은 뒤 다시 부른다. 취소하면 Cancelled */
    suspend fun <T> with(send: suspend (JSONObject?) -> T): T = try { send(null) } catch (e: ApiException) {
        val asks = e.extra?.optJSONArray("asks")?.objects(); if (e.code != 428 || asks.isNullOrEmpty()) throw e
        open?.done?.complete(null)
        val q = Q(asks, CompletableDeferred()); open = q
        val v = try { q.done.await() } finally { if (open === q) open = null }
        send(v ?: throw Cancelled())
    }
}

@Composable
fun DeckAskDialog() {
    val q = DeckAsk.open ?: return
    key(q) {
        val vals = remember { mutableStateMapOf<String, String>().apply { q.asks.forEach { a -> put(a.optString("name"), a.str("def") ?: "") } } }
        val focus = remember { FocusRequester() }; val firstText = q.asks.firstOrNull { (it.optJSONArray("choices")?.length() ?: 0) == 0 }
        fun ok() = q.done.complete(JSONObject().apply { q.asks.forEach { a -> put(a.optString("name"), vals[a.optString("name")] ?: "") } })
        val short = isShort()
        AskBox("값을 적어 주세요", { q.done.complete(null) },
            buttons = { if (short) Button(onClick = { ok() }) { Text("실행") }; TextButton(onClick = { q.done.complete(null) }) { Text("취소") }; if (!short) { Spacer(Modifier.width(6.dp)); Button(onClick = { ok() }) { Text("실행") } } },
            content = {
                Column(Modifier.widthIn(min = 320.dp).verticalScroll(rememberScrollState())) {
                    q.asks.forEach { a ->
                        val n = a.optString("name"); val c = a.optJSONArray("choices")?.let { l -> (0 until l.length()).map { l.optString(it) } } ?: emptyList()
                        if (c.isNotEmpty()) { androidx.compose.material3.Text(I18n.exactly(n), color = TextSub, fontSize = 13.sp, modifier = Modifier.padding(top = 8.dp, bottom = 4.dp)); Choice(c.associateWith { it }, vals[n] ?: c[0]) { vals[n] = it } }
                        else OutlinedTextField(vals[n] ?: "", { vals[n] = it }, label = { androidx.compose.material3.Text(I18n.exactly(n)) }, singleLine = q.asks.size > 1, maxLines = 4, keyboardOptions = KeyboardOptions(imeAction = if (a === q.asks.last()) ImeAction.Go else ImeAction.Next), keyboardActions = KeyboardActions(onGo = { ok() }),
                            modifier = Modifier.fillMaxWidth().padding(top = 6.dp).then(if (a === firstText) Modifier.focusRequester(focus) else Modifier))
                    }
                }
            })
        LaunchedEffect(Unit) { if (firstText != null) { delay(150); try { focus.requestFocus() } catch (_: Exception) {} } }
    }
}

// ───────── 누름 기록 ─────────

suspend fun takeBack(n: Int): String = PcClient.post("/api/deck/presses/$n/undo").optString("message")

@Composable
fun PressLogDialog(onDismiss: () -> Unit) {
    val scope = rememberCoroutineScope(); val toast = LocalToaster.current
    var r by remember { mutableStateOf<JSONObject?>(null) }; var err by remember { mutableStateOf<String?>(null) }; var nudge by remember { mutableIntStateOf(0) }
    LaunchedEffect(nudge) { while (true) { try { r = PcClient.getJson("/api/deck/presses"); err = null } catch (e: Exception) { err = if (e is ApiException && e.code == 404) NEED_PC_110 else e.message }; delay(3000) } }
    val time = remember { java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.ROOT) }
    AlertDialog(onDismissRequest = onDismiss, modifier = wide(), properties = wideProps(), title = { Text("누름 기록") }, confirmButton = { TextButton(onClick = onDismiss) { Text("닫기") } },
        dismissButton = { if ((r?.optJSONArray("items")?.length() ?: 0) > 0) TextButton(onClick = { scope.launch { try { PcClient.post("/api/deck/presses/clear") } catch (e: Exception) { toast.show(e.message ?: "실패", true) }; nudge++ } }) { Text("기록 지우기") } },
        text = {
            Column(Modifier.widthIn(min = 480.dp).verticalScroll(rememberScrollState())) {
                Text("모든 기기에서 누른 버튼입니다. PC 에 저장하지 않으며 TapDeck 을 끄면 사라집니다.", color = TextSub, fontSize = 12.sp, modifier = Modifier.padding(bottom = 6.dp))
                val l = r?.optJSONArray("items")?.objects()
                if (err != null) Text(err!!, color = Warn, fontSize = 13.sp) else if (l == null) Text("불러오는 중…", color = TextSub)
                else if (l.isEmpty()) Text(if (r?.optBoolean("on") == false) "PC 에서 누름 기록을 꺼 두었습니다" else "아직 누른 버튼이 없습니다", color = TextSub)
                l?.forEach { p ->
                    val undo = p.str("undo"); val ok = p.optBoolean("ok")
                    Row(Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Surface2.copy(alpha = 0.6f)).padding(horizontal = 12.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            androidx.compose.material3.Text(I18n.exactly(p.optString("label")).ifEmpty { tr(p.optString("what")) } + if (p.optInt("times") > 1) "  ×${p.optInt("times")}" else "", fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, color = TextMain)
                            androidx.compose.material3.Text(listOf(time.format(java.util.Date(p.optLong("at"))), p.optString("by"), tr(p.optString("what"))).filter { it.isNotEmpty() }.joinToString(" · "), fontSize = 12.sp, color = TextSub, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            if (!ok) Text(p.optString("message"), fontSize = 12.sp, color = Bad, maxLines = 2) else if (p.optBoolean("undone")) Text("되돌렸습니다", fontSize = 12.sp, color = Good) else if (undo != null) androidx.compose.material3.Text(tr("되돌리면: ") + tr(undo), fontSize = 12.sp, color = Accent, maxLines = 2)
                        }
                        if (undo != null) TextButton(onClick = { scope.launch { try { toast.show(takeBack(p.optInt("n"))) } catch (e: Exception) { toast.show(e.message ?: "실패", true) }; DeckLive.rev(); nudge++ } }) { Icon(Icons.Filled.Undo, null, Modifier.size(18.dp)); Text(" 되돌리기") }
                    }
                }
            }
        })
}

// ───────── 버튼 찾기 ─────────

class Found(val profile: String?, val preset: String, val pageId: String, val page: String, val id: String, val label: String, val icon: String, val color: String?, val what: String)

@Composable
fun FindButtonDialog(deck: JSONObject, onDismiss: () -> Unit, onPick: (Found) -> Unit) {
    var q by remember { mutableStateOf("") }; var others by remember { mutableStateOf<List<Found>>(emptyList()) }; val focus = remember { FocusRequester() }
    val words = q.split(' ').filter { it.isNotBlank() }
    val here = remember(q) {
        if (words.isEmpty()) emptyList() else deck.optJSONArray("pages")?.objects()?.flatMap { p -> p.optJSONArray("buttons")?.objects()?.filter { it.kind() != "empty" }?.map { b ->
            val what = when (b.kind()) { "folder" -> tr("폴더"); "slider" -> tr("슬라이더"); "dial" -> tr("회전 다이얼"); else -> tr(actionSummary(b.optJSONObject("action"))) }
            Found(null, "", p.optString("id"), p.optString("name"), b.optString("id"), b.optString("label"), b.str("icon") ?: "bolt", b.str("color"), what) to (p.optString("name") + "\n" + b.optString("label") + "\n" + b.optString("onLabel") + "\n" + what)
        } ?: emptyList() }?.filter { (_, t) -> words.all { w -> t.contains(w, true) } }?.map { it.first }?.take(40) ?: emptyList()
    }
    // 이 PC 의 다른 프리셋에서도 (PC 1.10 부터)
    LaunchedEffect(q) {
        others = emptyList(); if (words.isEmpty() || VersionMatch.pcBelow(1, 10)) return@LaunchedEffect
        delay(300)
        try { others = PcClient.getJson("/api/deck/find?q=" + Uri.encode(q)).optJSONArray("items")?.objects()?.filter { DeckSource.isLocal || it.optString("profile") != DeckSource.profileName }?.map { Found(it.optString("profile"), it.optString("preset"), it.optString("pageId"), it.optString("page"), it.optString("id"), it.optString("label"), it.optString("icon"), it.str("color"), it.optString("what")) } ?: emptyList() } catch (_: Exception) {}
    }
    @Composable fun Line(f: Found) = Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable { onPick(f) }.padding(horizontal = 8.dp, vertical = 7.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(36.dp).background(parseColor(f.color, Surface2), RoundedCornerShape(9.dp)), contentAlignment = Alignment.Center) { Icon(DeckIcons[f.icon] ?: Icons.Filled.Bolt, null, tint = Color.White, modifier = Modifier.size(20.dp)) }
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            androidx.compose.material3.Text(I18n.exactly(f.label).ifEmpty { f.what }, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis, color = TextMain)
            androidx.compose.material3.Text(listOf(if (f.profile != null) tr(f.preset) else "", I18n.exactly(f.page), f.what).filter { it.isNotEmpty() }.joinToString(" · "), fontSize = 12.sp, color = TextSub, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
    AskBox("버튼 찾기", onDismiss, buttons = { TextButton(onClick = onDismiss) { Text("닫기") } }, content = {
        Column(Modifier.widthIn(min = 440.dp)) {
            OutlinedTextField(q, { q = it }, singleLine = true, leadingIcon = { Icon(Icons.Filled.Search, null) }, placeholder = { Text("이름 · 페이지 · 하는 일") }, modifier = Modifier.fillMaxWidth().focusRequester(focus))
            Column(Modifier.heightIn(max = 420.dp).verticalScroll(rememberScrollState()).padding(top = 6.dp)) {
                here.forEach { Line(it) }
                if (others.isNotEmpty()) { Text("다른 프리셋", color = TextSub, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 10.dp, bottom = 2.dp)); others.forEach { Line(it) } }
                if (words.isNotEmpty() && here.isEmpty() && others.isEmpty()) Text("찾는 버튼이 없습니다", color = TextSub, fontSize = 13.sp, modifier = Modifier.padding(10.dp))
            }
        }
    })
    LaunchedEffect(Unit) { delay(150); try { focus.requestFocus() } catch (_: Exception) {} }
}

// ───────── 덱 파일 살펴보기 ─────────

/** 가져오려는 덱이 PC 에서 하는 일. 그대로 · 위험할 수 있는 동작을 빼고 · 그만두기 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun ImportReviewDialog(doc: JSONObject, onDismiss: () -> Unit, onTake: (JSONObject) -> Unit) {
    val scope = rememberCoroutineScope(); val toast = LocalToaster.current
    var r by remember { mutableStateOf<JSONObject?>(null) }; var err by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(doc) { try { r = PcClient.post("/api/deck/review", doc) } catch (e: Exception) { err = if (e is ApiException && e.code == 404) "PC 의 TapDeck 이 예전 버전이라 이 덱이 하는 일을 미리 볼 수 없습니다. 믿을 수 있는 파일일 때만 가져오세요." else e.message ?: "" } }
    val items = r?.optJSONArray("items")?.objects() ?: emptyList(); val risky = items.count { it.optInt("risk") >= 2 }
    AlertDialog(onDismissRequest = onDismiss, modifier = wide(), properties = wideProps(), title = if (isShort()) null else ({ Text("덱 파일 살펴보기") }),
        confirmButton = {
            FlowRow(horizontalArrangement = Arrangement.End) {
                TextButton(onClick = onDismiss) { Text("취소") }
                if (r != null || err != null) TextButton(onClick = { onTake(doc) }) { Text(if (risky == 0 && err == null) "가져오기" else "그대로 가져오기") }
                if (risky > 0) Button(onClick = { scope.launch { try { onTake(PcClient.post("/api/deck/safe?what=risky", doc).getJSONObject("deck")) } catch (e: Exception) { toast.show(e.message ?: "실패", true) } } }) { Text("위험할 수 있는 동작 빼고 가져오기") }
            }
        },
        text = {
            Column(Modifier.widthIn(min = 440.dp).verticalScroll(rememberScrollState())) {
                Text("지금 덱을 이 덱으로 바꿉니다. 바꾼 뒤에도 되돌리기로 돌아올 수 있습니다.", fontSize = 13.sp, color = TextSub)
                err?.let { Text(it, color = Warn, fontSize = 13.sp, modifier = Modifier.padding(top = 8.dp)) }
                if (r == null && err == null) Text("덱을 읽는 중…", color = TextSub, modifier = Modifier.padding(top = 8.dp))
                r?.let { x ->
                    val n = x.optInt("buttons")
                    Text(if (risky == 0) "버튼 ${n}개. 프로그램을 켜거나 글자를 치는 버튼은 없습니다." else "버튼 ${n}개 가운데 PC 에서 프로그램을 켜거나, 글자를 치거나, 밖으로 요청을 보내는 동작이 ${risky}개 있습니다. 모르는 사람이 만든 덱이면 아래를 읽어 보고 정하세요.", fontSize = 13.sp, color = TextMain, modifier = Modifier.padding(vertical = 8.dp))
                    items.forEach { i ->
                        Column(Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(9.dp)).background(Surface2.copy(alpha = 0.6f)).padding(horizontal = 10.dp, vertical = 6.dp)) {
                            androidx.compose.material3.Text(I18n.exactly(i.optString("label")).ifEmpty { "-" } + "  ·  " + tr(i.optString("what")), fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = if (i.optInt("risk") >= 2) Bad else TextMain)
                            if (i.optString("detail").isNotBlank()) androidx.compose.material3.Text(i.optString("detail"), fontSize = 12.sp, color = TextSub, maxLines = 5, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
        })
}

/** 내보내기 전에: 토큰 · 암호로 보이는 값이 있으면 뺄지 묻는다 (없거나 예전 PC 면 바로) */
@Composable
fun ExportAskDialog(n: Int, onDismiss: () -> Unit, onPick: (strip: Boolean) -> Unit) = AlertDialog(onDismissRequest = onDismiss, title = { Text("비밀 값을 뺄까요?") },
    text = { Text("이 덱에는 토큰이나 암호로 보이는 값이 ${n}개 있습니다. 다른 사람에게 줄 파일이면 빼고 내보내세요. 내가 백업하려는 것이면 그대로 두세요.") },
    confirmButton = { Button(onClick = { onPick(true) }) { Text("빼고 내보내기") } },
    dismissButton = { Row { TextButton(onClick = onDismiss) { Text("취소") }; TextButton(onClick = { onPick(false) }) { Text("그대로") } } })

// ───────── 타이머 · 세기 편집 ─────────

@Composable
private fun NumField(st: ActionState, k: String, label: String, def: Int, modifier: Modifier = Modifier, signed: Boolean = false) =
    OutlinedTextField(st.fields[k] ?: def.toString(), { v -> st.fields[k] = v.filterIndexed { i, c -> c.isDigit() || signed && i == 0 && c == '-' }.take(7) }, label = { Text(label) }, singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = if (signed) KeyboardType.Text else KeyboardType.Number), modifier = modifier.padding(bottom = 6.dp))

@Composable
fun MarkFields(st: ActionState, pages: List<JSONObject>, onTest: (JSONObject) -> Unit) {
    if (st.type == "count") {
        Choice(linkedMapOf("add" to "세기 (더하기 · 빼기)", "set" to "정한 수로 맞추기"), st.fields["op"]?.ifEmpty { null } ?: "add") { st.fields["op"] = it }; Spacer(Modifier.height(6.dp))
        if (st.fields["op"] == "set") NumField(st, "to", "맞출 수", 0, Modifier.fillMaxWidth(), true) else NumField(st, "by", "한 번에 더할 수 (빼려면 -1)", 1, Modifier.fillMaxWidth(), true)
        OutlinedTextField(st.fields["name"] ?: "", { st.fields["name"] = it }, label = { Text("이름 (같은 이름의 버튼끼리 한 수를 함께 셈)") }, placeholder = { Text("비우면 이 버튼만의 값") }, singleLine = true, modifier = Modifier.fillMaxWidth())
        Text("버튼에 센 수가 보입니다. 길게 누르기를 따로 정하지 않으면 길게 눌러 0 으로 돌립니다.", color = TextSub, fontSize = 11.sp)
    } else {
        val up = st.fields["up"] == "true"
        Choice(linkedMapOf("down" to "타이머 (남은 시간)", "up" to "스톱워치 (흐른 시간)"), if (up) "up" else "down") { st.fields["up"] = (it == "up").toString() }; Spacer(Modifier.height(6.dp))
        if (!up) {
            val sec = st.fields["sec"]?.toIntOrNull() ?: 300
            LaunchedEffect(Unit) { if (st.fields["min"] == null) { st.fields["min"] = (sec / 60).toString(); st.fields["s"] = (sec % 60).toString() } }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) { NumField(st, "min", "분", sec / 60, Modifier.weight(1f)); NumField(st, "s", "초", sec % 60, Modifier.weight(1f)) }
            OutlinedTextField(st.fields["title"] ?: "", { st.fields["title"] = it }, label = { Text("끝났을 때 알림에 보일 이름 (선택)") }, placeholder = { Text("예: 컵라면") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(bottom = 6.dp))
        }
        Text("누르면", color = TextSub, fontSize = 12.sp, modifier = Modifier.padding(top = 4.dp, bottom = 2.dp))
        Choice(linkedMapOf("toggle" to "시작 · 잠깐 멈춤", "start" to "처음부터 시작", "add" to "시간 더하기", "reset" to "처음으로"), st.fields["op"]?.ifEmpty { null } ?: "toggle") { st.fields["op"] = it }; Spacer(Modifier.height(6.dp))
        if (st.fields["op"] == "add") NumField(st, "by", "더할 시간 (초, 빼려면 -)", 60, Modifier.fillMaxWidth(), true)
        if (!up) {
            val done = remember { ActionState(st.fields["done"]?.let { try { JSONObject(it) } catch (_: Exception) { null } }) }
            var on by remember { mutableStateOf(!st.fields["done"].isNullOrEmpty()) }
            Row(verticalAlignment = Alignment.CenterVertically) { Text("끝나면 할 동작 (선택)", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f)); Switch(on, { on = it; if (!it) { st.then = null; st.fields.remove("done") } }) }
            if (on) { st.then = done; Column(Modifier.background(Surface2.copy(alpha = 0.4f), RoundedCornerShape(12.dp)).padding(10.dp)) { ActionEditor(done, pages, types = DoneTypes, onTest = onTest) } }
        }
        OutlinedTextField(st.fields["name"] ?: "", { st.fields["name"] = it }, label = { Text("이름 (같은 이름의 버튼끼리 한 타이머를 함께 씀)") }, placeholder = { Text("비우면 이 버튼만의 값") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(top = 6.dp))
        Text("남은 시간이 버튼에 보이고, 끝나면 PC 에 알림이 뜹니다. 길게 누르기를 따로 정하지 않으면 길게 눌러 처음으로 돌립니다.", color = TextSub, fontSize = 11.sp)
    }
}
private val DoneTypes by lazy { LinkedHashMap(ActionTypes).apply { remove("page"); remove("timer"); remove("count") } }

@Composable
fun VarsSwitch(st: ActionState) {
    Row(verticalAlignment = Alignment.CenterVertically) { Checkbox(st.fields["vars"] == "true", { st.fields["vars"] = it.toString() }); Text("누를 때 값 넣기", fontSize = 13.sp) }
    if (st.fields["vars"] == "true") Text("글자 안에 {묻기:이름} 을 적으면 누를 때 물어봅니다. {묻기:채널|일반,개발} 처럼 적으면 고르게 하고, {날짜} {시각} {클립보드} {세기:이름} 도 그때의 값으로 바뀝니다.", color = TextSub, fontSize = 11.sp)
}
