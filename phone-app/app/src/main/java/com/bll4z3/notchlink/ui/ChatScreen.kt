package com.bll4z3.notchlink.ui

import android.Manifest
import android.content.ClipData
import android.os.Build
import android.text.format.DateUtils
import android.text.format.Formatter
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.keyframes
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withLink
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.paging.compose.LazyPagingItems
import androidx.paging.compose.collectAsLazyPagingItems
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.data.Delivery
import com.bll4z3.notchlink.data.MessageEntity
import com.bll4z3.notchlink.data.RowKinds
import com.bll4z3.notchlink.data.ThreadRow
import com.bll4z3.notchlink.data.TransferEntity
import com.bll4z3.notchlink.data.TransferStates
import com.bll4z3.notchlink.link.FileTransfers
import androidx.activity.result.PickVisualMediaRequest
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.PairedPc
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Calendar
import java.util.Date

/**
 * The paired screen, in the notch's style: black, the accent glow, an island at the top with the PC and the connection,
 * and a thread whose bubbles move like the notch's Phone page (new ones spring in from their own side, neighbours glide
 * aside, groups reshape their corners, the PC's typing dots pulse). Long-press a bubble for Copy / Delete. The composer
 * always works: messages wait in the offline queue while the PC is away.
 */
@Composable
fun ChatScreen(vm: LinkViewModel, pc: PairedPc, onSettings: () -> Unit) {
    val state by vm.state.collectAsStateWithLifecycle()
    val typing by vm.pcTyping.collectAsStateWithLifecycle()
    val messages = vm.messages.collectAsLazyPagingItems()
    val snackbar = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()
    val listState = rememberLazyListState()
    var showStatus by remember { mutableStateOf(false) }
    val arrivals = remember { Arrivals() }
    val live by vm.transferLive.collectAsStateWithLifecycle()
    fun toast(text: String) { scope.launch { snackbar.showSnackbar(text) } }
    val fileActions = remember(vm) {
        FileActions(
            open = { t -> vm.openFile(t)?.let(::toast) },
            cancel = vm::cancelTransfer,
            sendAgain = { t -> vm.sendAgain(t) { n -> if (n == 0) toast("The file can't be read any more. Pick it again.") } },
            previewUri = vm::previewUri,
        )
    }

    // On screen: messages are read (and the PC told) as they arrive, and no notifications pop up.
    LifecycleResumeEffect(Unit) {
        vm.setChatVisible(true)
        onPauseOrDispose { vm.setChatVisible(false) }
    }
    AskForNotificationsOnce(vm)
    AskForStorageOnce(vm)

    // A new message at the bottom: follow it if the user is at (or near) the bottom; otherwise offer the pill.
    val newest = if (messages.itemCount > 0) messages.peek(0)?.m else null
    var unseenBelow by remember { mutableStateOf(false) }
    val atBottom by remember { derivedStateOf { listState.firstVisibleItemIndex <= 1 } }
    LaunchedEffect(newest?.id, typing) {
        if (newest == null) return@LaunchedEffect
        if (atBottom) listState.animateScrollToItem(0) else if (!newest.fromMe) unseenBelow = true
    }
    LaunchedEffect(atBottom) { if (atBottom) unseenBelow = false }

    Box(Modifier.fillMaxSize().background(Notch.Black)) {
        GlowBackdrop(active = state is LinkState.Connected)
        Column(Modifier.fillMaxSize().statusBarsPadding().imePadding()) {
            Row(
                Modifier.fillMaxWidth().padding(start = Notch.S4, end = Notch.S4, top = Notch.S2, bottom = Notch.S2),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(Modifier.weight(1f)) {
                    IslandHeader(pc.pcName, state, onClick = { showStatus = true })
                }
                TileIconButton(R.drawable.ic_settings, "Settings", onSettings, Modifier.padding(start = Notch.S3))
            }
            ConnectionBanner(vm, state)
            Box(Modifier.weight(1f).fillMaxWidth()) {
                Thread(
                    messages, typing, listState, arrivals, live, fileActions,
                    onCopyDone = { scope.launch { snackbar.showSnackbar("Copied") } },
                    onDelete = vm::delete,
                )
                // "New message ↓": pops in when one arrives while the user has scrolled up.
                androidx.compose.animation.AnimatedVisibility(
                    visible = unseenBelow,
                    enter = scaleIn(NotchMotion.pop(), initialScale = 0.6f) + fadeIn(tween(120)),
                    exit = scaleOut(tween(140), targetScale = 0.8f) + fadeOut(tween(140)),
                    modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = Notch.S3),
                ) {
                    PillButton(
                        "New message", icon = R.drawable.ic_arrow_down, style = PillStyle.Accent,
                        onClick = { scope.launch { listState.animateScrollToItem(0) } },
                    )
                }
                val far by remember { derivedStateOf { listState.firstVisibleItemIndex > 4 } }
                androidx.compose.animation.AnimatedVisibility(
                    visible = far && !unseenBelow,
                    enter = scaleIn(NotchMotion.pop(), initialScale = 0.6f) + fadeIn(tween(120)),
                    exit = scaleOut(tween(140), targetScale = 0.8f) + fadeOut(tween(140)),
                    modifier = Modifier.align(Alignment.BottomEnd).padding(Notch.S4),
                ) {
                    TileIconButton(R.drawable.ic_arrow_down, "Newest messages", { scope.launch { listState.animateScrollToItem(0) } })
                }
            }
            Composer(
                connected = state is LinkState.Connected,
                pcName = pc.pcName,
                onChanged = vm::composerChanged,
                onAttach = { uris ->
                    vm.sendFiles(uris) { n -> if (n < uris.size) toast(if (n == 0) "Couldn't read that file." else "Some files couldn't be read.") }
                    scope.launch { listState.animateScrollToItem(0) }
                },
                onSend = { text ->
                    vm.send(text) { error -> scope.launch { snackbar.showSnackbar(error) } }
                    scope.launch { listState.animateScrollToItem(0) }
                },
            )
        }
        SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter).navigationBarsPadding().padding(bottom = 80.dp))
    }

    if (showStatus) StatusDialog(pc, state, onRetry = { showStatus = false; vm.retry() }, onDismiss = { showStatus = false })
}

// ---- Status --------------------------------------------------------------------------------------------------------

@Composable
private fun StatusDialog(pc: PairedPc, state: LinkState, onRetry: () -> Unit, onDismiss: () -> Unit) {
    val text = when (state) {
        is LinkState.Connected -> "Connected to ${state.pcName} at ${state.address}.\nEncrypted (pinned certificate), protocol v${state.protocolVersion}."
        is LinkState.Connecting -> "Connecting to ${state.address}…"
        LinkState.Idle -> "Getting ready to connect…"
        is LinkState.Pairing -> "Pairing…"
        is LinkState.PairFailed -> state.reason
        is LinkState.Disconnected -> state.reason + if (!state.final) "\n\nRetrying by itself. Messages you send now go out when the PC is back." else ""
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = Notch.Card,
        shape = RoundedCornerShape(Notch.Radius),
        title = { Text(pc.pcName) },
        text = { Text(text, color = Notch.SecondaryText) },
        confirmButton = { TextButton(onClick = onDismiss) { Text("OK", color = Notch.PrimaryText) } },
        dismissButton = if (state !is LinkState.Connected) ({ TextButton(onClick = onRetry) { Text("Try now", color = Notch.AccentReadable) } }) else null,
    )
}

/** Shown only when the user must act: the PC dropped this pairing, or it stopped for good. Slides down from the island. */
@Composable
private fun ConnectionBanner(vm: LinkViewModel, state: LinkState) {
    val s = state as? LinkState.Disconnected
    val context = LocalContext.current
    var scanError by remember { mutableStateOf<String?>(null) }
    AnimatedVisibility(
        visible = s != null && s.final,
        enter = expandVertically(NotchMotion.morph()) + fadeIn(tween(200)),
        exit = shrinkVertically(tween(200)) + fadeOut(tween(150)),
    ) {
        val shown = s ?: return@AnimatedVisibility
        NotchCard(Modifier.fillMaxWidth().padding(horizontal = Notch.S4, vertical = Notch.S1)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                StatusDot(Notch.Danger, breathing = true)
                Text(shown.reason, style = MaterialTheme.typography.bodyMedium, color = Notch.PrimaryText, modifier = Modifier.padding(start = 10.dp))
            }
            Row(horizontalArrangement = Arrangement.spacedBy(Notch.S2), modifier = Modifier.padding(top = Notch.S3)) {
                if (shown.revoked) {
                    PillButton("Pair again", onClick = { scanPairingCode(context, onResult = { scanError = vm.pair(it) }, onError = { scanError = it }) })
                    PillButton("Forget this PC", onClick = vm::forget, style = PillStyle.Quiet)
                } else {
                    PillButton("Reconnect", onClick = vm::retry)
                }
            }
            scanError?.let { Text(it, color = Notch.Danger, style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(top = Notch.S2)) }
        }
    }
}

// ---- Thread --------------------------------------------------------------------------------------------------------

/**
 * Which bubbles still have to play their entrance. Only messages that arrive (or are sent) while the screen is open
 * spring in; history and older pages just appear. Several within a moment of each other form a burst and are
 * staggered (PhoneMotion.StaggerMs, capped at StaggerCapMs).
 */
private class Arrivals {
    val openedAt = System.currentTimeMillis()
    private val played = HashSet<String>()
    private var lastAt = 0L
    private var burst = 0

    fun shouldPlay(m: MessageEntity) = m.sortAt > openedAt && m.id !in played

    /** Marks [id] as played and returns how long it waits (ms) in its burst. */
    fun claim(id: String): Long {
        played += id
        val now = System.currentTimeMillis()
        burst = if (now - lastAt < 120) burst + 1 else 0
        lastAt = now
        return minOf(burst * NotchMotion.StaggerMs, NotchMotion.StaggerCapMs)
    }
}

@Composable
private fun Thread(
    messages: LazyPagingItems<ThreadRow>,
    typing: Boolean,
    listState: LazyListState,
    arrivals: Arrivals,
    live: Map<String, Long>,
    fileActions: FileActions,
    onCopyDone: () -> Unit,
    onDelete: (String) -> Unit,
) {
    if (messages.itemCount == 0 && !typing) {
        EmptyThread()
        return
    }
    // Newest at the bottom: index 0 is the newest message; the list grows upwards as older pages load.
    LazyColumn(
        state = listState,
        reverseLayout = true,
        contentPadding = PaddingValues(horizontal = Notch.S3, vertical = Notch.S2),
        modifier = Modifier.fillMaxSize().fadeTopEdge(),
    ) {
        if (typing) item(key = "typing") {
            TypingBubble(Modifier.animateItem(fadeInSpec = null, placementSpec = tween(NotchMotion.GlideMs, easing = FastOutSlowInEasing), fadeOutSpec = tween(NotchMotion.TypingOutMs)))
        }
        items(count = messages.itemCount, key = { i -> messages.peek(i)?.m?.id ?: "placeholder-$i" }) { i ->
            val row = messages[i] ?: return@items
            val m = row.m
            val t = row.t
            val newer = if (i > 0) messages.peek(i - 1)?.m else null
            val older = if (i + 1 < messages.itemCount) messages.peek(i + 1)?.m else null
            val joinsOlder = older != null && older.fromMe == m.fromMe && m.sortAt - older.sortAt < GROUP_MS && sameDay(older.sortAt, m.sortAt)
            val joinsNewer = newer != null && newer.fromMe == m.fromMe && newer.sortAt - m.sortAt < GROUP_MS && sameDay(newer.sortAt, m.sortAt)
            Column(
                Modifier.animateItem(
                    fadeInSpec = null, // the bubble plays its own entrance
                    placementSpec = tween(NotchMotion.GlideMs, easing = FastOutSlowInEasing),
                    fadeOutSpec = tween(160),
                ),
            ) {
                // A day separator above the first message of each day (only the order of items is reversed).
                if (older == null || !sameDay(older.sortAt, m.sortAt)) DaySeparator(m.sortAt)
                MessageRow(
                    m, t, t?.let { live[FileTransfers.key(it)] }, fileActions, joinsOlder, joinsNewer, arrivals, onCopyDone,
                    onDelete = { onDelete(m.id) },
                )
            }
        }
    }
}

/** Messages closer together than this (same sender) form one group: tighter spacing, one time stamp. */
private const val GROUP_MS = 2 * 60 * 1000L

@Composable
private fun EmptyThread() {
    Column(
        Modifier.fillMaxSize().padding(32.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        LinkIllustration(active = true)
        Gap(Notch.S5)
        Text("No messages yet", style = MaterialTheme.typography.titleMedium, color = Notch.PrimaryText)
        Gap(Notch.S1)
        Text(
            "Anything you send shows up on your PC's notch, and its replies land here.",
            style = MaterialTheme.typography.bodyMedium, color = Notch.SecondaryText, textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun DaySeparator(time: Long) {
    val label = when {
        DateUtils.isToday(time) -> "Today"
        DateUtils.isToday(time + DateUtils.DAY_IN_MILLIS) -> "Yesterday"
        else -> DateUtils.formatDateTime(null, time, DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_SHOW_WEEKDAY or DateUtils.FORMAT_ABBREV_ALL)
    }
    Box(Modifier.fillMaxWidth().padding(vertical = Notch.S3), contentAlignment = Alignment.Center) {
        Text(
            label, style = MaterialTheme.typography.labelSmall, color = Notch.SecondaryText,
            modifier = Modifier.clip(CircleShape).background(Notch.Tile).padding(horizontal = 12.dp, vertical = 5.dp),
        )
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun MessageRow(
    m: MessageEntity,
    t: TransferEntity?,
    liveBytes: Long?,
    fileActions: FileActions,
    joinsOlder: Boolean,
    joinsNewer: Boolean,
    arrivals: Arrivals,
    onCopyDone: () -> Unit,
    onDelete: () -> Unit,
) {
    val mine = m.fromMe
    // Corners: round outside, small where the group's bubbles meet, a tail on the group's last bubble (notch values).
    val round = NotchMotion.CornerRound
    val topInner by animateDpAsState(if (joinsOlder) NotchMotion.CornerJoined else round, tween(NotchMotion.CornerFadeMs), label = "top")
    val bottomInner by animateDpAsState(if (joinsNewer) NotchMotion.CornerJoined else NotchMotion.CornerTail, tween(NotchMotion.CornerFadeMs), label = "bottom")
    val shape = if (mine) RoundedCornerShape(round, topInner, bottomInner, round) else RoundedCornerShape(topInner, round, round, bottomInner)
    val container = if (mine) Notch.Accent else Notch.Bubble
    val content = if (mine) Notch.OnAccent else Notch.PrimaryText

    // Entrance: from its own side, rising, growing; a spring with a hint of overshoot.
    val play = remember(m.id) { arrivals.shouldPlay(m) }
    val progress = remember(m.id) { Animatable(if (play) 0f else 1f) }
    LaunchedEffect(m.id) {
        if (play) {
            delay(arrivals.claim(m.id))
            progress.animateTo(1f, NotchMotion.arrive())
        }
    }
    val density = LocalDensity.current
    val slide = with(density) { NotchMotion.ArriveSlideX.toPx() } * if (mine) 1f else -1f
    val rise = with(density) { NotchMotion.ArriveRiseY.toPx() }

    var menu by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }
    val haptics = LocalHapticFeedback.current
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    // A press squashes the bubble toward its tail (and it stays a little in while its menu is open); letting go springs
    // back with a hint of bounce. A soft wash lights it while the finger is down.
    val interaction = remember { MutableInteractionSource() }
    val down by interaction.collectIsPressedAsState()
    val pressed by animateFloatAsState(if (down) 0.955f else if (menu) 0.975f else 1f, if (down) tween(90) else NotchMotion.pop(), label = "held")
    val wash by animateFloatAsState(if (down || menu) 1f else 0f, tween(if (down) 70 else 260), label = "wash")
    // Deleting: the bubble shrinks toward its tail and fades, then it's removed and the rest glide into place.
    val leave = remember { Animatable(1f) }

    Column(
        Modifier.fillMaxWidth().padding(top = if (joinsOlder) NotchMotion.GroupedGap else NotchMotion.GroupGap),
        horizontalAlignment = if (mine) Alignment.End else Alignment.Start,
    ) {
        Box(
            Modifier.graphicsLayer {
                val p = progress.value
                translationX = (1 - p) * slide
                translationY = (1 - p) * rise
                val l = leave.value
                val s = (NotchMotion.ArriveStartScale + (1 - NotchMotion.ArriveStartScale) * p) * pressed * (0.86f + 0.14f * l)
                scaleX = s
                scaleY = s
                alpha = p.coerceIn(0f, 1f) * l
                transformOrigin = TransformOrigin(if (mine) 1f else 0f, 1f)
            },
        ) {
            Box(
                Modifier
                    .widthIn(max = 300.dp)
                    .clip(shape)
                    .background(container)
                    .background(Color.White.copy(alpha = (if (mine) 0.14f else 0.07f) * wash))
                    .combinedClickable(
                        interactionSource = interaction,
                        indication = null,
                        onClick = { if (t != null && (t.fromMe || t.state == TransferStates.DONE) && !t.active) fileActions.open(t) },
                        onLongClick = { haptics.performHapticFeedback(HapticFeedbackType.LongPress); menu = true },
                        onLongClickLabel = "Message options",
                    ),
            ) {
                if (m.kind == RowKinds.FILE) FileBody(m, t, liveBytes, content, fileActions, Modifier.padding(horizontal = 14.dp, vertical = 9.dp))
                else MessageBody(m, content, Modifier.padding(horizontal = 14.dp, vertical = 9.dp))
            }
            NotchMenu(
                expanded = menu,
                onDismiss = { menu = false },
                alignEnd = mine,
                items = buildList {
                    add(NotchMenuItem("Copy", R.drawable.ic_copy) {
                        scope.launch {
                            clipboard.setClipEntry(ClipEntry(ClipData.newPlainText("Message", copyText(m))))
                            if (Build.VERSION.SDK_INT < 33) onCopyDone() // Android 13+ confirms copies itself
                        }
                    })
                    if (t != null && !t.active && (t.fromMe || t.state == TransferStates.DONE)) add(NotchMenuItem("Open", R.drawable.ic_open) { fileActions.open(t) })
                    if (t != null && t.active) add(NotchMenuItem("Cancel", R.drawable.ic_close) { fileActions.cancel(t) })
                    add(NotchMenuItem("Delete", R.drawable.ic_delete, danger = true) { confirmDelete = true })
                },
            )
        }
        AnimatedVisibility(
            visible = !joinsNewer,
            enter = fadeIn(tween(200)) + expandVertically(tween(200)),
            exit = fadeOut(tween(120)) + shrinkVertically(tween(160)),
        ) {
            MessageMeta(m, Modifier.padding(horizontal = 6.dp, vertical = 4.dp))
        }
    }

    if (confirmDelete) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            containerColor = Notch.Card,
            shape = RoundedCornerShape(Notch.Radius),
            title = { Text("Delete this message?") },
            text = {
                Text(
                    when {
                        t != null && t.active -> "The file stops moving and the message is deleted from this phone."
                        mine && m.delivery == Delivery.QUEUED -> "It's deleted from this phone and won't be sent."
                        m.kind == RowKinds.FILE && !mine -> "The message is deleted from this phone. A saved file stays in Downloads."
                        else -> "It's deleted from this phone only. The PC keeps its copy."
                    },
                    color = Notch.SecondaryText,
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmDelete = false
                    scope.launch {
                        leave.animateTo(0f, tween(180))
                        onDelete()
                    }
                }) { Text("Delete", color = Notch.Danger) }
            },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel", color = Notch.PrimaryText) } },
        )
    }
}

@Composable
private fun MessageBody(m: MessageEntity, color: Color, modifier: Modifier) {
    val linkStyle = TextLinkStyles(SpanStyle(textDecoration = TextDecoration.Underline, fontWeight = FontWeight.Medium))
    val body = MaterialTheme.typography.bodyLarge.copy(color = color)
    when (m.kind) {
        RowKinds.TEXT -> Text(linkify(m.text.orEmpty(), linkStyle), style = body, modifier = modifier)
        RowKinds.LINK -> Column(modifier, verticalArrangement = Arrangement.spacedBy(2.dp)) {
            m.title?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.titleSmall, color = color) }
            m.url?.let { url ->
                Text(
                    buildAnnotatedString { withLink(LinkAnnotation.Url(url, linkStyle)) { append(url) } },
                    style = MaterialTheme.typography.bodyMedium.copy(color = color), maxLines = 3, overflow = TextOverflow.Ellipsis,
                )
            }
            m.text?.takeIf { it.isNotBlank() }?.let { Text(linkify(it, linkStyle), style = body) }
        }
        else -> Text(
            "Unsupported message, update the app",
            style = body.copy(fontStyle = FontStyle.Italic, color = color.copy(alpha = 0.75f)), modifier = modifier,
        )
    }
}

/** Time, and for my messages a tick that changes with a little pop: clock = waiting, ✓ sent, ✓✓ delivered, accent ✓✓ read. */
@Composable
private fun MessageMeta(m: MessageEntity, modifier: Modifier) {
    val timeFormat = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }
    Row(modifier, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(timeFormat.format(Date(m.sentAt)), style = MaterialTheme.typography.labelSmall, color = Notch.TertiaryText)
        if (m.fromMe) {
            AnimatedContent(
                targetState = m.delivery,
                transitionSpec = { (scaleIn(NotchMotion.pop(), initialScale = 0.5f) + fadeIn(tween(150))) togetherWith fadeOut(tween(100)) },
                label = "tick",
            ) { delivery ->
                val (icon, label) = when (delivery) {
                    Delivery.QUEUED -> R.drawable.ic_clock to "Waiting to send"
                    Delivery.SENT -> R.drawable.ic_tick to "Sent"
                    Delivery.DELIVERED -> R.drawable.ic_double_tick to "Delivered"
                    else -> R.drawable.ic_double_tick to "Read"
                }
                Icon(
                    painterResource(icon), contentDescription = label,
                    tint = if (delivery == Delivery.READ) Notch.AccentReadable else Notch.TertiaryText,
                    modifier = Modifier.size(14.dp),
                )
            }
        }
    }
}

/** The PC typing: a bubble that springs in and three dots pulsing in turn (the notch's timing). */
@Composable
private fun TypingBubble(modifier: Modifier = Modifier) {
    val scale = remember { Animatable(NotchMotion.TypingStartScale) }
    LaunchedEffect(Unit) { scale.animateTo(1f, NotchMotion.typingIn()) }
    val transition = rememberInfiniteTransition(label = "dots")
    Box(modifier.fillMaxWidth().padding(top = NotchMotion.GroupGap)) {
        Row(
            Modifier
                .graphicsLayer { scaleX = scale.value; scaleY = scale.value; transformOrigin = TransformOrigin(0f, 1f) }
                .clip(RoundedCornerShape(NotchMotion.CornerRound, NotchMotion.CornerRound, NotchMotion.CornerRound, NotchMotion.CornerTail))
                .background(Notch.Bubble)
                .padding(horizontal = 16.dp, vertical = 15.dp),
            horizontalArrangement = Arrangement.spacedBy(5.dp),
        ) {
            repeat(3) { i ->
                val a by transition.animateFloat(
                    initialValue = 0.3f, targetValue = 0.3f,
                    animationSpec = infiniteRepeatable(
                        keyframes {
                            durationMillis = NotchMotion.DotPeriodMs
                            val start = i * NotchMotion.DotStaggerMs
                            0.3f at start
                            1f at start + 260
                            0.3f at start + 560
                        },
                    ),
                    label = "dot $i",
                )
                Box(
                    Modifier.size(7.dp).graphicsLayer { alpha = a; translationY = -(a - 0.3f) * 4f }
                        .clip(CircleShape).background(Notch.PrimaryText),
                )
            }
        }
    }
}

// ---- Composer ------------------------------------------------------------------------------------------------------

/** The notch's message box: a capsule input, and a send button that lights up in the accent when there's text. */
@Composable
private fun Composer(connected: Boolean, pcName: String, onChanged: (String) -> Unit, onAttach: (List<android.net.Uri>) -> Unit, onSend: (String) -> Unit) {
    var text by rememberSaveable { mutableStateOf("") }
    var attachMenu by remember { mutableStateOf(false) }
    val pickMedia = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(MAX_PICK)) { uris -> onAttach(uris) }
    val pickFiles = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris -> onAttach(uris) }
    val canSend = text.isNotBlank()
    fun send() {
        if (!canSend) return
        onSend(text)
        text = ""
    }
    Row(
        Modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = Notch.S3, vertical = Notch.S2),
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.spacedBy(Notch.S2),
    ) {
        // The notch's + : photos and videos (the system photo picker, no permission) or any files.
        Box {
            // The + turns into × while its menu is open (a springy quarter-ish turn).
            val turn by animateFloatAsState(if (attachMenu) 45f else 0f, NotchMotion.pop(), label = "attach turn")
            TileIconButton(R.drawable.ic_attach, "Send files", { attachMenu = true }, Modifier.graphicsLayer { rotationZ = turn }, size = 48.dp)
            NotchMenu(
                expanded = attachMenu,
                onDismiss = { attachMenu = false },
                preferAbove = true,
                items = listOf(
                    NotchMenuItem("Photos & videos", R.drawable.ic_image) {
                        pickMedia.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo))
                    },
                    NotchMenuItem("Files", R.drawable.ic_file) { pickFiles.launch(arrayOf("*/*")) },
                ),
            )
        }
        NotchTextField(
            value = text,
            onValueChange = { text = it; onChanged(it) },
            placeholder = if (connected) "Message $pcName" else "Message (sends when connected)",
            singleLine = false,
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
            modifier = Modifier.weight(1f),
        )
        val bg by animateColorAsState(if (canSend) Notch.Accent else Notch.Tile, tween(200), label = "send bg")
        val iconScale by animateFloatAsState(if (canSend) 1f else 0.85f, NotchMotion.pop(), label = "send icon")
        val interaction = remember { MutableInteractionSource() }
        Box(
            Modifier
                .pressScale(interaction, 0.88f)
                .size(48.dp)
                .clip(CircleShape)
                .background(bg)
                .border(1.dp, if (canSend) Color.Transparent else Notch.TileBorder, CircleShape)
                .clickable(interaction, indication = null, enabled = canSend, role = Role.Button, onClickLabel = "Send") { send() },
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painterResource(R.drawable.ic_send), contentDescription = "Send",
                tint = if (canSend) Notch.OnAccent else Notch.TertiaryText,
                modifier = Modifier.size(20.dp).graphicsLayer { scaleX = iconScale; scaleY = iconScale },
            )
        }
    }
}

// ---- Helpers -------------------------------------------------------------------------------------------------------

/** At most this many photos and videos per pick. */
private const val MAX_PICK = 50

/**
 * Android 8–9: asks once for the storage permission, so files from the PC go to Download/Notch Link (Android 10+ needs
 * none). Without it they're kept in the app's own Downloads folder.
 */
@Composable
private fun AskForStorageOnce(vm: LinkViewModel) {
    if (Build.VERSION.SDK_INT >= 29) return
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }
    LaunchedEffect(Unit) {
        if (!vm.askedStoragePermission) {
            vm.askedStoragePermission = true
            @Suppress("DEPRECATION")
            launcher.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        }
    }
}

/** Asks for the notification permission (Android 13+) the first time the chat opens; after that it's in Settings. */
@Composable
private fun AskForNotificationsOnce(vm: LinkViewModel) {
    if (Build.VERSION.SDK_INT < 33) return
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }
    LaunchedEffect(Unit) {
        if (!vm.askedNotificationPermission && !vm.canPostNotifications) {
            vm.askedNotificationPermission = true
            launcher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }
}

private val urlPattern = Regex("""\bhttps?://[^\s<>"]+""", RegexOption.IGNORE_CASE)

/** The text with every http(s) URL clickable (opens in the browser). */
private fun linkify(text: String, style: TextLinkStyles): AnnotatedString = buildAnnotatedString {
    var last = 0
    for (match in urlPattern.findAll(text)) {
        val url = match.value.trimEnd('.', ',', ')', '!', '?', ';', ':', '\'')
        val end = match.range.first + url.length
        append(text, last, match.range.first)
        withLink(LinkAnnotation.Url(url, style)) { append(url) }
        last = end
    }
    append(text, last, text.length)
}

private fun copyText(m: MessageEntity): String = when (m.kind) {
    RowKinds.LINK -> listOfNotNull(m.url, m.text?.takeIf { it.isNotBlank() }).joinToString("\n")
    RowKinds.FILE -> m.fileName.orEmpty()
    else -> m.text.orEmpty()
}

private fun sameDay(a: Long, b: Long): Boolean {
    val ca = Calendar.getInstance().apply { timeInMillis = a }
    val cb = Calendar.getInstance().apply { timeInMillis = b }
    return ca.get(Calendar.YEAR) == cb.get(Calendar.YEAR) && ca.get(Calendar.DAY_OF_YEAR) == cb.get(Calendar.DAY_OF_YEAR)
}
