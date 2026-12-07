package com.bll4z3.notchlink.ui

import android.Manifest
import android.content.ClipData
import android.os.Build
import android.text.format.DateUtils
import android.text.format.Formatter
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SmallFloatingActionButton
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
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
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.PairedPc
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Calendar
import java.util.Date

/**
 * The paired screen: a messages-style thread with the PC. Bubbles grouped by sender, day separators, delivered/read
 * ticks, clickable links, long-press Copy / Delete, the PC's typing bubble, and a composer that always works (messages
 * wait in the offline queue while the PC is away). The top bar shows the PC and the connection; Settings is one tap.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ChatScreen(vm: LinkViewModel, pc: PairedPc, onSettings: () -> Unit) {
    val state by vm.state.collectAsStateWithLifecycle()
    val typing by vm.pcTyping.collectAsStateWithLifecycle()
    val messages = vm.messages.collectAsLazyPagingItems()
    val snackbar = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()
    val listState = rememberLazyListState()
    var showStatus by remember { mutableStateOf(false) }
    val scrollBehavior = TopAppBarDefaults.pinnedScrollBehavior()

    // On screen: messages are read (and the PC told) as they arrive, and no notifications pop up.
    LifecycleResumeEffect(Unit) {
        vm.setChatVisible(true)
        onPauseOrDispose { vm.setChatVisible(false) }
    }
    AskForNotificationsOnce(vm)

    // A new message at the bottom: follow it if the user is already at (or near) the bottom.
    val newestId = if (messages.itemCount > 0) messages.peek(0)?.id else null
    LaunchedEffect(newestId, typing) {
        if (listState.firstVisibleItemIndex <= 2) listState.animateScrollToItem(0)
    }

    Scaffold(
        modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        topBar = {
            TopAppBar(
                title = { ChatTitle(pc, state, onClick = { showStatus = true }) },
                actions = {
                    IconButton(onClick = onSettings) {
                        Icon(painterResource(R.drawable.ic_settings), contentDescription = "Settings")
                    }
                },
                scrollBehavior = scrollBehavior,
            )
        },
        snackbarHost = { SnackbarHost(snackbar) },
    ) { padding ->
        Column(Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding).imePadding()) {
            ConnectionBanner(vm, state)
            Box(Modifier.weight(1f).fillMaxWidth()) {
                Thread(messages, typing, listState, onCopyDone = { scope.launch { snackbar.showSnackbar("Copied") } }, onDelete = vm::delete)
                val showJump by remember { derivedStateOf { listState.firstVisibleItemIndex > 3 } }
                androidx.compose.animation.AnimatedVisibility(
                    visible = showJump,
                    enter = fadeIn() + scaleIn(),
                    exit = fadeOut() + scaleOut(),
                    modifier = Modifier.align(Alignment.BottomEnd).padding(16.dp),
                ) {
                    SmallFloatingActionButton(onClick = { scope.launch { listState.animateScrollToItem(0) } }) {
                        Icon(painterResource(R.drawable.ic_arrow_down), contentDescription = "Newest messages")
                    }
                }
            }
            Composer(
                connected = state is LinkState.Connected,
                pcName = pc.pcName,
                onChanged = vm::composerChanged,
                onSend = { text ->
                    vm.send(text) { error -> scope.launch { snackbar.showSnackbar(error) } }
                    scope.launch { listState.animateScrollToItem(0) }
                },
            )
        }
    }

    if (showStatus) StatusDialog(pc, state, onRetry = { showStatus = false; vm.retry() }, onDismiss = { showStatus = false })
}

// ---- Top bar ------------------------------------------------------------------------------------------------------

/** Short connection label and its dot colour. */
@Composable
private fun statusLabel(state: LinkState): Pair<String, Color> = when (state) {
    is LinkState.Connected -> "Connected" to MaterialTheme.colorScheme.primary
    is LinkState.Connecting, LinkState.Idle, is LinkState.Pairing -> "Connecting…" to MaterialTheme.colorScheme.outline
    is LinkState.Disconnected -> if (state.final) "Not connected" to MaterialTheme.colorScheme.error
    else "Reconnecting…" to MaterialTheme.colorScheme.outline
    is LinkState.PairFailed -> "Not connected" to MaterialTheme.colorScheme.error
}

@Composable
private fun ChatTitle(pc: PairedPc, state: LinkState, onClick: () -> Unit) {
    val (label, color) = statusLabel(state)
    val dot by animateColorAsState(color, label = "status dot")
    Column(Modifier.clickable(onClick = onClick, onClickLabel = "Connection details")) {
        Text(pc.pcName, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(8.dp).background(dot, CircleShape))
            Spacer(Modifier.width(6.dp))
            Text(label, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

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
        title = { Text(pc.pcName) },
        text = { Text(text) },
        confirmButton = { TextButton(onClick = onDismiss) { Text("OK") } },
        dismissButton = if (state !is LinkState.Connected) ({ TextButton(onClick = onRetry) { Text("Try now") } }) else null,
    )
}

/** Shown only when the user must act: the PC dropped this pairing, or it stopped for good (e.g. replaced). */
@Composable
private fun ConnectionBanner(vm: LinkViewModel, state: LinkState) {
    val s = state as? LinkState.Disconnected ?: return
    if (!s.final) return
    val context = LocalContext.current
    var scanError by remember { mutableStateOf<String?>(null) }
    Surface(color = MaterialTheme.colorScheme.errorContainer, modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(s.reason, color = MaterialTheme.colorScheme.onErrorContainer, style = MaterialTheme.typography.bodyMedium)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (s.revoked) {
                    Button(onClick = { scanPairingCode(context, onResult = { scanError = vm.pair(it) }, onError = { scanError = it }) }) {
                        Text("Pair again")
                    }
                    OutlinedButton(onClick = vm::forget) { Text("Forget this PC") }
                } else {
                    Button(onClick = vm::retry) { Text("Reconnect") }
                }
            }
            scanError?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
        }
    }
}

// ---- Thread -------------------------------------------------------------------------------------------------------

/** Messages closer together than this (same sender) form one group: tighter spacing, one time stamp. */
private const val GROUP_MS = 2 * 60 * 1000L

@Composable
private fun Thread(
    messages: LazyPagingItems<MessageEntity>,
    typing: Boolean,
    listState: androidx.compose.foundation.lazy.LazyListState,
    onCopyDone: () -> Unit,
    onDelete: (String) -> Unit,
) {
    if (messages.itemCount == 0 && !typing) {
        Box(Modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
            Text(
                "No messages yet.\nAnything you send appears on your PC's notch.",
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = androidx.compose.ui.text.style.TextAlign.Center,
            )
        }
        return
    }
    // Newest at the bottom: index 0 is the newest message, and the list grows upwards as older pages load.
    LazyColumn(
        state = listState,
        reverseLayout = true,
        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 8.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        if (typing) item(key = "typing") { TypingBubble(Modifier.animateItem()) }
        items(count = messages.itemCount, key = { i -> messages.peek(i)?.id ?: "placeholder-$i" }) { i ->
            val m = messages[i] ?: return@items
            val newer = if (i > 0) messages.peek(i - 1) else null
            val older = if (i + 1 < messages.itemCount) messages.peek(i + 1) else null
            val joinsOlder = older != null && older.fromMe == m.fromMe && m.sortAt - older.sortAt < GROUP_MS && sameDay(older.sortAt, m.sortAt)
            val joinsNewer = newer != null && newer.fromMe == m.fromMe && newer.sortAt - m.sortAt < GROUP_MS && sameDay(newer.sortAt, m.sortAt)
            Column(Modifier.animateItem()) {
                // A day separator above the first message of each day (only the order of items is reversed).
                if (older == null || !sameDay(older.sortAt, m.sortAt)) DaySeparator(m.sortAt)
                MessageRow(
                    m = m,
                    joinsOlder = joinsOlder,
                    joinsNewer = joinsNewer,
                    onCopyDone = onCopyDone,
                    onDelete = { onDelete(m.id) },
                )
            }
        }
    }
}

@Composable
private fun DaySeparator(time: Long) {
    val label = when {
        DateUtils.isToday(time) -> "Today"
        DateUtils.isToday(time + DateUtils.DAY_IN_MILLIS) -> "Yesterday"
        else -> DateUtils.formatDateTime(null, time, DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_SHOW_WEEKDAY or DateUtils.FORMAT_ABBREV_ALL)
    }
    Box(Modifier.fillMaxWidth().padding(vertical = 12.dp), contentAlignment = Alignment.Center) {
        Text(label, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun MessageRow(m: MessageEntity, joinsOlder: Boolean, joinsNewer: Boolean, onCopyDone: () -> Unit, onDelete: () -> Unit) {
    val mine = m.fromMe
    val big = 20.dp
    val small = 6.dp
    // The sender's side gets small corners where the bubble joins its neighbours in a group.
    val shape = if (mine) RoundedCornerShape(big, if (joinsOlder) small else big, if (joinsNewer) small else big, big)
    else RoundedCornerShape(if (joinsOlder) small else big, big, big, if (joinsNewer) small else big)
    val container = if (mine) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceContainerHigh
    val content = if (mine) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurface
    var menu by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }
    val haptics = LocalHapticFeedback.current
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()

    Column(
        Modifier.fillMaxWidth().padding(top = if (joinsOlder) 2.dp else 8.dp),
        horizontalAlignment = if (mine) Alignment.End else Alignment.Start,
    ) {
        Box {
            Surface(
                color = container,
                contentColor = content,
                shape = shape,
                modifier = Modifier
                    .widthIn(max = 300.dp)
                    .combinedClickable(
                        onClick = {},
                        onLongClick = { haptics.performHapticFeedback(HapticFeedbackType.LongPress); menu = true },
                        onLongClickLabel = "Message options",
                    ),
            ) {
                MessageBody(m, Modifier.padding(horizontal = 14.dp, vertical = 9.dp))
            }
            DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                DropdownMenuItem(text = { Text("Copy") }, onClick = {
                    menu = false
                    scope.launch {
                        clipboard.setClipEntry(ClipEntry(ClipData.newPlainText("Message", copyText(m))))
                        // Android 13+ shows its own "Copied" confirmation.
                        if (Build.VERSION.SDK_INT < 33) onCopyDone()
                    }
                })
                DropdownMenuItem(text = { Text("Delete") }, onClick = { menu = false; confirmDelete = true })
            }
        }
        if (!joinsNewer) MessageMeta(m, Modifier.padding(horizontal = 6.dp, vertical = 3.dp))
    }

    if (confirmDelete) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text("Delete this message?") },
            text = {
                Text(
                    if (mine && m.delivery == Delivery.QUEUED) "It's deleted from this phone and won't be sent."
                    else "It's deleted from this phone only. The PC keeps its copy.",
                )
            },
            confirmButton = { TextButton(onClick = { confirmDelete = false; onDelete() }) { Text("Delete") } },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun MessageBody(m: MessageEntity, modifier: Modifier) {
    val linkStyle = TextLinkStyles(SpanStyle(textDecoration = TextDecoration.Underline, fontWeight = FontWeight.Medium))
    when (m.kind) {
        RowKinds.TEXT -> Text(linkify(m.text.orEmpty(), linkStyle), style = MaterialTheme.typography.bodyLarge, modifier = modifier)
        RowKinds.LINK -> Column(modifier, verticalArrangement = Arrangement.spacedBy(2.dp)) {
            m.title?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.titleSmall) }
            m.url?.let { url ->
                Text(
                    buildAnnotatedString { withLink(LinkAnnotation.Url(url, linkStyle)) { append(url) } },
                    style = MaterialTheme.typography.bodyMedium,
                    maxLines = 3,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            m.text?.takeIf { it.isNotBlank() }?.let { Text(linkify(it, linkStyle), style = MaterialTheme.typography.bodyLarge) }
        }
        RowKinds.FILE -> {
            val context = LocalContext.current
            Row(modifier, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Icon(painterResource(R.drawable.ic_file), contentDescription = null)
                Column {
                    Text(m.fileName ?: "File", style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    val size = m.fileSize?.let { Formatter.formatShortFileSize(context, it) }
                    Text(
                        listOfNotNull(size, "File transfer arrives in a later version").joinToString(" · "),
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        }
        else -> Text(
            "Unsupported message, update the app",
            style = MaterialTheme.typography.bodyLarge.copy(fontStyle = FontStyle.Italic),
            modifier = modifier,
        )
    }
}

/** Time, and for my messages a tick: clock = waiting to send, ✓ sent, ✓✓ delivered, ✓✓ coloured = read. */
@Composable
private fun MessageMeta(m: MessageEntity, modifier: Modifier) {
    val timeFormat = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    Row(modifier, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(timeFormat.format(Date(m.sentAt)), style = MaterialTheme.typography.labelSmall, color = muted)
        if (m.fromMe) {
            val (icon, label) = when (m.delivery) {
                Delivery.QUEUED -> R.drawable.ic_clock to "Waiting to send"
                Delivery.SENT -> R.drawable.ic_tick to "Sent"
                Delivery.DELIVERED -> R.drawable.ic_double_tick to "Delivered"
                else -> R.drawable.ic_double_tick to "Read"
            }
            Icon(
                painterResource(icon),
                contentDescription = label,
                tint = if (m.delivery == Delivery.READ) MaterialTheme.colorScheme.primary else muted,
                modifier = Modifier.size(14.dp),
            )
        }
    }
}

/** Three dots that pulse in turn while the PC types. */
@Composable
private fun TypingBubble(modifier: Modifier = Modifier) {
    var phase by remember { mutableStateOf(0) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(350)
            phase = (phase + 1) % 3
        }
    }
    Box(modifier.fillMaxWidth().padding(top = 8.dp)) {
        Surface(color = MaterialTheme.colorScheme.surfaceContainerHigh, shape = RoundedCornerShape(20.dp)) {
            Row(Modifier.padding(horizontal = 16.dp, vertical = 14.dp), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                repeat(3) { i ->
                    val alpha = if (i == phase) 1f else 0.35f
                    Box(Modifier.size(7.dp).background(MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = alpha), CircleShape))
                }
            }
        }
    }
}

// ---- Composer -----------------------------------------------------------------------------------------------------

@Composable
private fun Composer(connected: Boolean, pcName: String, onChanged: (String) -> Unit, onSend: (String) -> Unit) {
    var text by rememberSaveable { mutableStateOf("") }
    fun send() {
        if (text.isBlank()) return
        onSend(text)
        text = ""
    }
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 8.dp),
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        TextField(
            value = text,
            onValueChange = { text = it; onChanged(it) },
            placeholder = { Text(if (connected) "Message $pcName" else "Message (sends when connected)") },
            maxLines = 6,
            shape = RoundedCornerShape(24.dp),
            colors = TextFieldDefaults.colors(
                focusedIndicatorColor = Color.Transparent,
                unfocusedIndicatorColor = Color.Transparent,
                disabledIndicatorColor = Color.Transparent,
            ),
            modifier = Modifier.weight(1f),
        )
        FilledIconButton(onClick = ::send, enabled = text.isNotBlank(), modifier = Modifier.size(52.dp)) {
            Icon(painterResource(R.drawable.ic_send), contentDescription = "Send")
        }
    }
}

// ---- Helpers ------------------------------------------------------------------------------------------------------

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
