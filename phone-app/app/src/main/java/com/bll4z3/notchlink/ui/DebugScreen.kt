package com.bll4z3.notchlink.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.link.ChatItem
import com.bll4z3.notchlink.link.Delivery
import com.bll4z3.notchlink.link.DiscoveredPc
import com.bll4z3.notchlink.link.LinkState
import java.text.DateFormat
import java.util.Date

/**
 * Phase 3's bare-bones screen: connection status, the PCs found on the network (or an IP typed by hand), a plain list
 * of sent and received messages, and a text box with Send. Deliberately unstyled; the real chat UI is Phase 6.
 */
@Composable
fun DebugScreen(vm: LinkViewModel, modifier: Modifier = Modifier) {
    val state by vm.state.collectAsStateWithLifecycle()
    val items by vm.items.collectAsStateWithLifecycle()
    val pcs by vm.pcs.collectAsStateWithLifecycle()
    val searching by vm.searching.collectAsStateWithLifecycle()
    val discoveryError by vm.discoveryError.collectAsStateWithLifecycle()

    Column(modifier.fillMaxSize().imePadding().padding(16.dp)) {
        StatusLine(state, onDisconnect = vm::disconnect)
        Spacer(Modifier.height(8.dp))

        if (state !is LinkState.Connected && state !is LinkState.Connecting) {
            PcPicker(pcs, searching, discoveryError, vm.lastManualAddress, onPick = vm::connect, onManual = vm::connectManual)
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
        }

        Messages(items, Modifier.weight(1f))
        Composer(enabled = state is LinkState.Connected, onSend = vm::send)
    }
}

@Composable
private fun StatusLine(state: LinkState, onDisconnect: () -> Unit) {
    val text = when (state) {
        LinkState.Idle -> "Not connected"
        is LinkState.Connecting -> "Connecting to ${state.address}…"
        is LinkState.Connected -> "Connected to ${state.pcName} (${state.address}, protocol v${state.protocolVersion})"
        is LinkState.Disconnected -> state.reason
    }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text("Notch Link", style = MaterialTheme.typography.titleLarge)
            Text(
                text,
                style = MaterialTheme.typography.bodyMedium,
                color = if (state is LinkState.Disconnected) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (state is LinkState.Connected || state is LinkState.Connecting) {
            OutlinedButton(onClick = onDisconnect) { Text("Disconnect") }
        }
    }
}

@Composable
private fun PcPicker(
    pcs: List<DiscoveredPc>,
    searching: Boolean,
    error: String?,
    lastManual: String,
    onPick: (DiscoveredPc) -> Unit,
    onManual: (String) -> String?,
) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text("PCs on this network", style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
        if (searching) CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
    }
    when {
        error != null -> Text(error, color = MaterialTheme.colorScheme.error)
        pcs.isEmpty() -> Text(
            if (searching) "Searching… (turn on Notch Link in the notch's Settings)" else "Not searching",
            style = MaterialTheme.typography.bodySmall,
        )
    }
    pcs.forEach { pc ->
        Row(
            Modifier.fillMaxWidth().clickable { onPick(pc) }.padding(vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.weight(1f)) {
                Text(pc.pcName, fontWeight = FontWeight.SemiBold)
                Text("${pc.host}:${pc.port}" + (pc.protocolVersion?.let { " · protocol v$it" } ?: ""), style = MaterialTheme.typography.bodySmall)
            }
            Text("Connect", color = MaterialTheme.colorScheme.primary)
        }
    }

    var address by rememberSaveable { mutableStateOf(lastManual) }
    var manualError by remember { mutableStateOf<String?>(null) }
    Spacer(Modifier.height(8.dp))
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(
            value = address,
            onValueChange = { address = it; manualError = null },
            label = { Text("Or enter the PC's IP") },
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
