package com.bll4z3.notchlink.ui

import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.PairedPc
import com.bll4z3.notchlink.protocol.ProtocolInfo

/** Notch Link settings: the paired PC, connecting by IP, background connection, notifications, battery, history, unpair. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(vm: LinkViewModel, pc: PairedPc, onBack: () -> Unit) {
    val state by vm.state.collectAsStateWithLifecycle()
    val background by vm.background.collectAsStateWithLifecycle()
    val notifications by vm.notifications.collectAsStateWithLifecycle()
    val count by vm.messageCount.collectAsStateWithLifecycle(0)
    val context = LocalContext.current
    var confirmUnpair by remember { mutableStateOf(false) }
    var confirmClear by remember { mutableStateOf(false) }
    // Re-read on resume: the user may come back from Android's settings pages.
    var canNotify by remember { mutableStateOf(vm.canPostNotifications) }
    var unrestricted by remember { mutableStateOf(isUnrestricted(context)) }
    LifecycleResumeEffect(Unit) {
        canNotify = vm.canPostNotifications
        unrestricted = isUnrestricted(context)
        onPauseOrDispose { }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Settings") },
                navigationIcon = {
                    IconButton(onClick = onBack) { Icon(painterResource(R.drawable.ic_back), contentDescription = "Back") }
                },
            )
        },
    ) { padding ->
        Column(Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())) {
            Section("Paired PC")
            val address = (state as? LinkState.Connected)?.address ?: pc.lastIp
            ListItem(
                headlineContent = { Text(pc.pcName) },
                supportingContent = {
                    Text(
                        listOfNotNull(
                            connectionText(state),
                            address?.let { "Address: $it" },
                            "Certificate: ${pc.fingerprint.take(16).chunked(4).joinToString(" ")}…",
                        ).joinToString("\n"),
                    )
                },
            )
            if (state !is LinkState.Connected) ManualConnect(vm.lastManualAddress, vm::connectManual)

            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            Section("Background")
            ToggleRow(
                title = "Keep connected in the background",
                text = "Messages from your PC arrive even when the app is closed. Android shows a small, silent " +
                    "notification while this is on.",
                checked = background,
                onChange = vm::setBackground,
            )
            ListItem(
                headlineContent = { Text("Battery") },
                supportingContent = {
                    Text(
                        (if (unrestricted) "Battery use is unrestricted. " else "Android may pause Notch Link to save battery. ") +
                            if (Build.MANUFACTURER.equals("samsung", ignoreCase = true)) {
                                "On Samsung: App info ▸ Battery ▸ Unrestricted, and make sure Notch Link isn't in " +
                                    "Settings ▸ Battery ▸ Background usage limits (Sleeping or Deep sleeping apps)."
                            } else {
                                "For the most reliable connection, set Notch Link's battery use to Unrestricted."
                            },
                    )
                },
            )
            OutlinedButton(
                onClick = {
                    context.startActivity(
                        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    )
                },
                modifier = Modifier.padding(horizontal = 16.dp),
            ) { Text("Open app info") }

            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            Section("Notifications")
            ToggleRow(
                title = "Message notifications",
                text = if (canNotify) "A notification for each message from your PC, with Reply."
                else "Android has notifications turned off for Notch Link.",
                checked = notifications,
                onChange = vm::setNotifications,
            )
            OutlinedButton(
                onClick = {
                    context.startActivity(
                        Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                            .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    )
                },
                modifier = Modifier.padding(horizontal = 16.dp),
            ) { Text("Notification settings") }

            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            Section("Chat")
            ListItem(
                headlineContent = { Text("Clear chat history") },
                supportingContent = { Text("$count message${if (count == 1) "" else "s"} on this phone. Your PC keeps its own copy.") },
                trailingContent = { TextButton(onClick = { confirmClear = true }, enabled = count > 0) { Text("Clear") } },
            )

            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            Button(
                onClick = { confirmUnpair = true },
                colors = ButtonDefaults.buttonColors(
                    containerColor = MaterialTheme.colorScheme.errorContainer,
                    contentColor = MaterialTheme.colorScheme.onErrorContainer,
                ),
                modifier = Modifier.padding(16.dp).fillMaxWidth(),
            ) { Text("Unpair from ${pc.pcName}") }
            Text(
                "Notch Link ${BuildConfig.VERSION_NAME} · protocol v${ProtocolInfo.VERSION}",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp),
            )
            Spacer(Modifier.height(24.dp))
        }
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
    if (confirmClear) {
        AlertDialog(
            onDismissRequest = { confirmClear = false },
            title = { Text("Clear chat history?") },
            text = { Text("Deletes every message on this phone, including any still waiting to be sent. This can't be undone.") },
            confirmButton = { TextButton(onClick = { confirmClear = false; vm.clearHistory() }) { Text("Clear") } },
            dismissButton = { TextButton(onClick = { confirmClear = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun Section(title: String) {
    Text(
        title,
        style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary,
        modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 4.dp),
    )
}

@Composable
private fun ToggleRow(title: String, text: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    ListItem(
        headlineContent = { Text(title) },
        supportingContent = { Text(text) },
        trailingContent = { Switch(checked = checked, onCheckedChange = onChange) },
        modifier = Modifier,
    )
}

private fun connectionText(state: LinkState): String = when (state) {
    is LinkState.Connected -> "Connected, encrypted (protocol v${state.protocolVersion})"
    is LinkState.Connecting -> "Connecting to ${state.address}…"
    LinkState.Idle -> "Not connected"
    is LinkState.Pairing -> "Pairing…"
    is LinkState.PairFailed -> state.reason
    is LinkState.Disconnected -> state.reason
}

private fun isUnrestricted(context: android.content.Context): Boolean =
    context.getSystemService(PowerManager::class.java)?.isIgnoringBatteryOptimizations(context.packageName) == true

/** Fallback when the PC isn't found by itself: its IP, typed by hand (still encrypted, pinned and with the token). */
@Composable
private fun ManualConnect(lastManual: String, onManual: (String) -> String?) {
    var address by rememberSaveable { mutableStateOf(lastManual) }
    var manualError by remember { mutableStateOf<String?>(null) }
    Column(Modifier.padding(horizontal = 16.dp)) {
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
}
