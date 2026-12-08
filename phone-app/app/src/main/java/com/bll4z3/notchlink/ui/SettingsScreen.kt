package com.bll4z3.notchlink.ui

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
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
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.update.UpdateState
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.PairedPc
import com.bll4z3.notchlink.protocol.ProtocolInfo
import com.bll4z3.notchlink.ui.theme.AccentColors
import com.bll4z3.notchlink.ui.theme.AccentPresets
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchAccent
import com.bll4z3.notchlink.ui.theme.NotchMotion
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Icon
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import kotlinx.coroutines.delay

/**
 * Notch Link settings in the notch's style: black, hairline cards, white switches. The cards come in one after another
 * (the notch's staggered entrance). Paired PC, connecting by IP, background connection, battery, notifications,
 * history, unpair.
 */
@Composable
fun SettingsScreen(vm: LinkViewModel, pc: PairedPc, onBack: () -> Unit) {
    val state by vm.state.collectAsStateWithLifecycle()
    val background by vm.background.collectAsStateWithLifecycle()
    val notifications by vm.notifications.collectAsStateWithLifecycle()
    val autoUpdates by vm.autoCheckUpdates.collectAsStateWithLifecycle()
    val updateState by vm.updateState.collectAsStateWithLifecycle()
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
    val connected = state is LinkState.Connected

    Box(Modifier.fillMaxSize().background(Notch.Black)) {
        GlowBackdrop(active = connected, height = 300.dp)
        Column(
            Modifier.fillMaxSize().statusBarsPadding().verticalScroll(rememberScrollState())
                .navigationBarsPadding().padding(horizontal = Notch.S4),
        ) {
            Row(Modifier.padding(vertical = Notch.S2), verticalAlignment = Alignment.CenterVertically) {
                TileIconButton(R.drawable.ic_back, "Back", onBack)
                Text("Settings", style = MaterialTheme.typography.headlineSmall, color = Notch.PrimaryText, modifier = Modifier.padding(start = Notch.S3))
            }

            Staggered(0) {
                SectionLabel("Paired PC", Modifier.padding(top = Notch.S4))
                NotchCard(Modifier.fillMaxWidth()) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(pc.pcName, style = MaterialTheme.typography.titleMedium, color = Notch.PrimaryText, modifier = Modifier.weight(1f))
                        val (label, color) = statusOf(state)
                        StatusDot(color, breathing = !connected)
                        Text(label, style = MaterialTheme.typography.labelMedium, color = Notch.SecondaryText, modifier = Modifier.padding(start = 6.dp))
                    }
                    val address = (state as? LinkState.Connected)?.address ?: pc.lastIp
                    Text(
                        listOfNotNull(
                            connectionText(state),
                            address?.let { "Address  $it" },
                            "Certificate  ${pc.fingerprint.take(16).chunked(4).joinToString(" ")}…",
                        ).joinToString("\n"),
                        style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText,
                        modifier = Modifier.padding(top = Notch.S2),
                    )
                    AnimatedVisibility(
                        visible = !connected,
                        enter = expandVertically(NotchMotion.morph()) + fadeIn(),
                        exit = shrinkVertically(tween(200)) + fadeOut(),
                    ) {
                        Column {
                            CardDivider()
                            ManualConnect(vm.lastManualAddress, vm::connectManual)
                        }
                    }
                }
            }

            Staggered(1) {
                SectionLabel("Background", Modifier.padding(top = Notch.S5))
                NotchCard(Modifier.fillMaxWidth()) {
                    ToggleRow(
                        "Keep connected in the background",
                        "Messages from your PC arrive even when the app is closed. Android shows a small, silent notification while this is on.",
                        background, vm::setBackground,
                    )
                    CardDivider()
                    Text("Battery", style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
                    Text(
                        (if (unrestricted) "Battery use is unrestricted. " else "Android may pause Notch Link to save battery. ") +
                            if (Build.MANUFACTURER.equals("samsung", ignoreCase = true)) {
                                "On Samsung: App info ▸ Battery ▸ Unrestricted, and keep Notch Link out of Settings ▸ Battery ▸ Background usage limits (Sleeping or Deep sleeping apps)."
                            } else {
                                "For the most reliable connection, set Notch Link's battery use to Unrestricted."
                            },
                        style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText, modifier = Modifier.padding(top = 2.dp),
                    )
                    PillButton(
                        "Open app info", style = PillStyle.Quiet, modifier = Modifier.padding(top = Notch.S3),
                        onClick = {
                            context.startActivity(
                                Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
                                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                            )
                        },
                    )
                }
            }

            Staggered(2) {
                SectionLabel("Notifications", Modifier.padding(top = Notch.S5))
                NotchCard(Modifier.fillMaxWidth()) {
                    ToggleRow(
                        "Message notifications",
                        if (canNotify) "A notification for each message from your PC, with Reply." else "Android has notifications turned off for Notch Link.",
                        notifications, vm::setNotifications,
                    )
                    PillButton(
                        "Notification settings", style = PillStyle.Quiet, modifier = Modifier.padding(top = Notch.S3),
                        onClick = {
                            context.startActivity(
                                Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                                    .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                            )
                        },
                    )
                }
            }

            Staggered(3) {
                SectionLabel("Appearance", Modifier.padding(top = Notch.S5))
                NotchCard(Modifier.fillMaxWidth()) {
                    Text("Accent colour", style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
                    Text(
                        "Your bubbles, buttons and the glow. The same colours as the notch's Customisation tab.",
                        style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText, modifier = Modifier.padding(top = 2.dp),
                    )
                    AccentSwatches(NotchAccent.presetId, vm::setAccent, Modifier.padding(top = Notch.S3))
                }
            }

            Staggered(4) {
                SectionLabel("Chat", Modifier.padding(top = Notch.S5))
                NotchCard(Modifier.fillMaxWidth()) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("Chat history", style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
                            Text(
                                "$count message${if (count == 1) "" else "s"} on this phone. Your PC keeps its own copy.",
                                style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText,
                            )
                        }
                        PillButton("Clear", onClick = { confirmClear = true }, style = PillStyle.Quiet, enabled = count > 0, modifier = Modifier.padding(start = Notch.S3))
                    }
                }
            }

            Staggered(5) {
                SectionLabel("Updates", Modifier.padding(top = Notch.S5))
                NotchCard(Modifier.fillMaxWidth()) {
                    ToggleRow(
                        "Check for updates automatically",
                        "Once a day. A notification when a new version is ready to download.",
                        autoUpdates, vm::setAutoCheckUpdates,
                    )
                    Row(Modifier.padding(top = Notch.S3), verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            when (val u = updateState) {
                                UpdateState.Checking -> "Checking…"
                                UpdateState.UpToDate -> "You're up to date (${BuildConfig.VERSION_NAME})"
                                is UpdateState.Available -> "Version ${u.info.version} is available"
                                is UpdateState.Failed -> u.reason
                                UpdateState.Idle -> "Version ${BuildConfig.VERSION_NAME}"
                            },
                            style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText, modifier = Modifier.weight(1f),
                        )
                        val available = updateState as? UpdateState.Available
                        if (available != null) {
                            PillButton("Download", modifier = Modifier.padding(start = Notch.S3), onClick = {
                                context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(available.info.downloadUrl)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                            })
                        } else {
                            PillButton(
                                "Check now", style = PillStyle.Quiet, enabled = updateState != UpdateState.Checking,
                                modifier = Modifier.padding(start = Notch.S3), onClick = vm::checkForUpdates,
                            )
                        }
                    }
                }
            }

            Staggered(6) {
                PillButton(
                    "Unpair from ${pc.pcName}", onClick = { confirmUnpair = true }, style = PillStyle.Danger,
                    modifier = Modifier.fillMaxWidth().padding(top = Notch.S5),
                )
                Text(
                    "Notch Link ${BuildConfig.VERSION_NAME} · protocol v${ProtocolInfo.VERSION}",
                    style = MaterialTheme.typography.labelSmall, color = Notch.TertiaryText,
                    modifier = Modifier.fillMaxWidth().padding(vertical = Notch.S5),
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                )
            }
        }
    }

    if (confirmUnpair) {
        NotchDialog(
            title = "Unpair from ${pc.pcName}?",
            text = "This phone forgets the PC, and the PC forgets this phone. To connect again you'll need to scan a new pairing code.",
            confirm = "Unpair", onConfirm = { confirmUnpair = false; vm.unpair() }, onDismiss = { confirmUnpair = false },
        )
    }
    if (confirmClear) {
        NotchDialog(
            title = "Clear chat history?",
            text = "Deletes every message on this phone, including any still waiting to be sent. This can't be undone.",
            confirm = "Clear", onConfirm = { confirmClear = false; vm.clearHistory() }, onDismiss = { confirmClear = false },
        )
    }
}

/** A block that fades and rises into place [index] steps after the screen opens (the notch's staggered entrance). */
@Composable
private fun Staggered(index: Int, content: @Composable () -> Unit) {
    val p = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        delay(40L + index * NotchMotion.StaggerMs)
        p.animateTo(1f, NotchMotion.arrive())
    }
    val rise = with(LocalDensity.current) { 16.dp.toPx() }
    Column(Modifier.graphicsLayer { alpha = p.value.coerceIn(0f, 1f); translationY = (1 - p.value) * rise }) { content() }
}

/**
 * The notch's accent presets as round swatches, two rows of five. The picked one wears a ring and a tick and grows a
 * little (a spring, like the notch's swatches).
 */
@Composable
private fun AccentSwatches(selected: String, onPick: (String) -> Unit, modifier: Modifier = Modifier) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(Notch.S3)) {
        AccentPresets.All.chunked(5).forEach { row ->
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                row.forEach { preset ->
                    val picked = preset.id == selected
                    val scale by animateFloatAsState(if (picked) 1.08f else 1f, NotchMotion.pop(), label = "swatch")
                    val ring by animateColorAsState(if (picked) Notch.PrimaryText else Color.Transparent, tween(180), label = "ring")
                    Box(
                        Modifier
                            .size(48.dp)
                            .graphicsLayer { scaleX = scale; scaleY = scale }
                            .border(2.dp, ring, CircleShape)
                            .padding(5.dp)
                            .clip(CircleShape)
                            .background(preset.color)
                            .clickable(role = Role.RadioButton, onClickLabel = preset.name) { onPick(preset.id) }
                            .semantics { contentDescription = preset.name; this.selected = picked },
                        contentAlignment = Alignment.Center,
                    ) {
                        androidx.compose.animation.AnimatedVisibility(
                            visible = picked,
                            enter = scaleIn(NotchMotion.pop(), initialScale = 0.4f) + fadeIn(tween(120)),
                            exit = scaleOut(tween(120)) + fadeOut(tween(120)),
                        ) {
                            Icon(
                                painterResource(R.drawable.ic_tick), contentDescription = null,
                                tint = AccentColors.from(preset.color).onAccent, modifier = Modifier.size(18.dp),
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun ToggleRow(title: String, text: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = Notch.S3)) {
            Text(title, style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
            Text(text, style = MaterialTheme.typography.bodySmall, color = Notch.SecondaryText, modifier = Modifier.padding(top = 2.dp))
        }
        NotchSwitch(checked, onChange)
    }
}

@Composable
fun NotchDialog(title: String, text: String, confirm: String, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = Notch.Card,
        shape = RoundedCornerShape(Notch.Radius),
        title = { Text(title, color = Notch.PrimaryText) },
        text = { Text(text, color = Notch.SecondaryText) },
        confirmButton = { TextButton(onClick = onConfirm) { Text(confirm, color = Notch.Danger) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel", color = Notch.PrimaryText) } },
    )
}

private fun connectionText(state: LinkState): String = when (state) {
    is LinkState.Connected -> "Encrypted · protocol v${state.protocolVersion}"
    is LinkState.Connecting -> "Connecting to ${state.address}…"
    LinkState.Idle -> "Not connected"
    is LinkState.Pairing -> "Pairing…"
    is LinkState.PairFailed -> state.reason
    is LinkState.Disconnected -> state.reason
}

private fun isUnrestricted(context: Context): Boolean =
    context.getSystemService(PowerManager::class.java)?.isIgnoringBatteryOptimizations(context.packageName) == true

/** Fallback when the PC isn't found by itself: its IP, typed by hand (still encrypted, pinned and with the token). */
@Composable
private fun ManualConnect(lastManual: String, onManual: (String) -> String?) {
    var address by rememberSaveable { mutableStateOf(lastManual) }
    var manualError by remember { mutableStateOf<String?>(null) }
    Text("Not found? Enter the PC's IP", style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
    Row(Modifier.padding(top = Notch.S2), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Notch.S2)) {
        NotchTextField(
            value = address,
            onValueChange = { address = it; manualError = null },
            placeholder = "192.168.1.20",
            isError = manualError != null,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Go),
            keyboardActions = KeyboardActions(onGo = { manualError = onManual(address) }),
            modifier = Modifier.weight(1f),
        )
        PillButton("Connect", onClick = { manualError = onManual(address) })
    }
    manualError?.let { Text(it, color = Notch.Danger, style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(top = 6.dp)) }
}
