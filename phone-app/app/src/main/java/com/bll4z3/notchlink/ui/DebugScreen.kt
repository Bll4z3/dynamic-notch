package com.bll4z3.notchlink.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.link.ChatItem
import com.bll4z3.notchlink.link.Delivery
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.PairedPc
import java.text.DateFormat
import java.util.Date

/**
 * The paired screen, still bare-bones (the real chat UI is Phase 6): the paired PC with the connection status and
 * Unpair, "Pair again" / "Forget" when the PC no longer accepts this phone, an IP box for connecting by hand, a plain
 * list of sent and received messages, and a text box with Send.
 */
@Composable
fun DebugScreen(vm: LinkViewModel, pc: PairedPc, modifier: Modifier = Modifier) {
    val state by vm.state.collectAsStateWithLifecycle()
    val items by vm.items.collectAsStateWithLifecycle()
    val context = LocalContext.current
    var scanError by remember { mutableStateOf<String?>(null) }
    var confirmUnpair by remember { mutableStateOf(false) }

    Column(modifier.fillMaxSize().imePadding().padding(16.dp)) {
        StatusLine(pc, state, onUnpair = { confirmUnpair = true })
        val s = state
        if (s is LinkState.Disconnected && s.revoked) {
            // The PC dropped this pairing (unpaired there while the phone was away) or its certificate changed.
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 8.dp)) {
                Button(onClick = { scanPairingCode(context, onResult = { scanError = vm.pair(it) }, onError = { scanError = it }) }) {
                    Text("Pair again")
                }
                OutlinedButton(onClick = vm::forget) { Text("Forget this PC") }
            }
            scanError?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
        } else if (s is LinkState.Disconnected && s.final) {
            OutlinedButton(onClick = vm::retry, modifier = Modifier.padding(top = 8.dp)) { Text("Reconnect") }
        }
        if (s !is LinkState.Connected && s !is LinkState.Connecting) {
            Spacer(Modifier.height(8.dp))
            ManualConnect(vm.lastManualAddress, onManual = vm::connectManual)
        }
        HorizontalDivider(Modifier.padding(vertical = 8.dp))

        Messages(items, Modifier.weight(1f))
        Composer(enabled = state is LinkState.Connected, onSend = vm::send)
    }

    if (confirmUnpair) {
        AlertDialog(
            onDismissRequest = { confirmUnpair = false },
            title = { Text("Unpair from ${pc.pcName}?") },
            text = { Text("This phone forgets the PC, and the PC forgets this phone. To connect again you'll need to scan a new pairing code.") },
            confirmButton = { TextButton(onClick = { confirmUnpair = false; vm.unpair() }) { Text("Unpair") } },
            dismissButton = { TextButton(onClick = { confirmUnpair = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun StatusLine(pc: PairedPc, state: LinkState, onUnpair: () -> Unit) {
    val text = when (state) {
        LinkState.Idle -> "Not connected"
        is LinkState.Connecting -> "Connecting to ${state.address}…"
        is LinkState.Pairing -> "Pairing…"
        is LinkState.PairFailed -> state.reason
        is LinkState.Connected -> "Connected (${state.address}, encrypted, protocol v${state.protocolVersion})"
        is LinkState.Disconnected -> state.reason
    }
    val bad = state is LinkState.Disconnected || state is LinkState.PairFailed
    Row(verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(pc.pcName, style = MaterialTheme.typography.titleLarge)
            Text(
                text,
                style = MaterialTheme.typography.bodyMedium,
                color = if (bad) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        OutlinedButton(onClick = onUnpair) { Text("Unpair") }
    }
}

/** Fallback when the PC isn't found by itself: its IP, typed by hand (still encrypted, pinned and with the token). */
@Composable
private fun ManualConnect(lastManual: String, onManual: (String) -> String?) {
    var address by rememberSaveable { mutableStateOf(lastManual) }
    var manualError by remember { mutableStateOf<String?>(null) }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(
            value = address,
            onValueChange = { address = it; manualError = null },
            label = { Text("Not found? Enter the PC's IP") },
            placeholder = { Text("192.168.1.20") },
            singleLine = true,
            isError = manualError != null,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Go),
            keyboardActions = KeyboardActions(onGo = { manualError = onManual(address) }),
            modifier = Modifier.weight(1f),
        )
        Button(onClick = { manualError = onManual(address) }) { Text("Connect") }
    }
    manualError?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
}

@Composable
private fun Messages(items: List<ChatItem>, modifier: Modifier) {
    val listState = rememberLazyListState()
    LaunchedEffect(items.size) { if (items.isNotEmpty()) listState.animateScrollToItem(items.lastIndex) }
    val timeFormat = remember { DateFormat.getTimeInstance(DateFormat.SHORT) }
    if (items.isEmpty()) {
        Text("No messages yet.", style = MaterialTheme.typography.bodySmall, modifier = modifier)
        return
    }
    LazyColumn(modifier, state = listState) {
        items(items, key = { it.id }) { item ->
            val who = when {
                item.system -> "•"
                item.fromMe -> "Me"
                else -> "PC"
            }
            val tick = if (!item.fromMe) "" else when (item.delivery) {
                Delivery.Sending -> " …"
                Delivery.Sent -> " ✓"
                Delivery.Delivered -> " ✓✓"
                Delivery.Read -> " ✓✓ read"
                Delivery.Failed -> " ✗ not sent"
            }
            Text(
                "${timeFormat.format(Date(item.time))}  $who: ${item.text}$tick",
                style = MaterialTheme.typography.bodyMedium,
                color = if (item.system) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.onSurface,
                modifier = Modifier.padding(vertical = 4.dp),
            )
        }
    }
}

@Composable
private fun Composer(enabled: Boolean, onSend: (String) -> Boolean) {
    var text by rememberSaveable { mutableStateOf("") }
    fun send() {
        if (onSend(text)) text = ""
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 8.dp)) {
        OutlinedTextField(
            value = text,
            onValueChange = { text = it },
            placeholder = { Text(if (enabled) "Message" else "Connect to a PC first") },
            enabled = enabled,
            maxLines = 4,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
            keyboardActions = KeyboardActions(onSend = { send() }),
            modifier = Modifier.weight(1f),
        )
        Button(onClick = ::send, enabled = enabled && text.isNotBlank()) { Text("Send") }
    }
}
