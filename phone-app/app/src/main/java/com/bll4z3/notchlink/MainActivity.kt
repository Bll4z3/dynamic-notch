package com.bll4z3.notchlink

import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.SystemBarStyle
import androidx.activity.enableEdgeToEdge
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.ui.Alignment
import androidx.compose.ui.text.style.TextAlign
import com.bll4z3.notchlink.ui.GlowBackdrop
import com.bll4z3.notchlink.ui.LinkIllustration
import com.bll4z3.notchlink.ui.PillButton
import com.bll4z3.notchlink.ui.PillStyle
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import com.bll4z3.notchlink.ui.ChatScreen
import com.bll4z3.notchlink.ui.SettingsScreen
import com.bll4z3.notchlink.ui.LinkViewModel
import com.bll4z3.notchlink.ui.PairScreen
import com.bll4z3.notchlink.ui.theme.NotchLinkTheme

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Black like the notch: light status and navigation bar icons on every Android theme.
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
        )
        setContent {
            NotchLinkTheme {
                Surface(Modifier.fillMaxSize(), color = Notch.Black) {
                    LocalNetworkGate {
                        val vm: LinkViewModel = viewModel()
                        // Keep connected while the app is on screen; the foreground service (if turned on) keeps the
                        // link up in the background.
                        LifecycleResumeEffect(Unit) {
                            vm.resume()
                            onPauseOrDispose { vm.pause() }
                        }
                        val loaded by vm.loaded.collectAsStateWithLifecycle()
                        val paired by vm.paired.collectAsStateWithLifecycle()
                        var settingsOpen by rememberSaveable { mutableStateOf(false) }
                        val pc = paired
                        if (pc != null) LaunchedEffect(pc.pcId, pc.token) { vm.pairedChanged() } // start the background connection
                        if (pc == null) LaunchedEffect(Unit) { settingsOpen = false }
                        val screen = when {
                            !loaded -> Screen.Loading // reading the pairing (a moment at start-up)
                            pc == null -> Screen.Pair
                            settingsOpen -> Screen.Settings
                            else -> Screen.Chat
                        }
                        if (screen == Screen.Settings) BackHandler { settingsOpen = false }
                        // Screens slide and fade into each other: Settings comes in from the right over the chat;
                        // pairing → chat rises with a little scale, like the notch opening.
                        AnimatedContent(
                            targetState = screen,
                            transitionSpec = {
                                when {
                                    targetState == Screen.Settings ->
                                        (slideInHorizontally(NotchMotion.morph()) { it / 3 } + fadeIn(tween(220))) togetherWith
                                            (slideOutHorizontally(tween(260)) { -it / 8 } + fadeOut(tween(200)))
                                    initialState == Screen.Settings ->
                                        (slideInHorizontally(NotchMotion.morph()) { -it / 8 } + fadeIn(tween(220))) togetherWith
                                            (slideOutHorizontally(tween(240)) { it / 3 } + fadeOut(tween(180)))
                                    else ->
                                        (fadeIn(tween(320)) + scaleIn(NotchMotion.morph(), initialScale = 0.96f)) togetherWith fadeOut(tween(200))
                                }
                            },
                            label = "screen",
                        ) { s ->
                            val current = paired
                            when {
                                s == Screen.Pair -> PairScreen(vm)
                                s == Screen.Chat && current != null -> ChatScreen(vm, current, onSettings = { settingsOpen = true })
                                s == Screen.Settings && current != null -> SettingsScreen(vm, current, onBack = { settingsOpen = false })
                                else -> Box(Modifier.fillMaxSize())
                            }
                        }
                    }
                }
            }
        }
    }
}

/** Android 17+ (API 37): local network access is a runtime permission (Nearby devices). Older versions don't need it. */
private const val ACCESS_LOCAL_NETWORK = "android.permission.ACCESS_LOCAL_NETWORK"
private val needsLocalNetworkPermission = Build.VERSION.SDK_INT >= 37

private enum class Screen { Loading, Pair, Chat, Settings }

@Composable
private fun LocalNetworkGate(content: @Composable () -> Unit) {
    if (!needsLocalNetworkPermission) {
        content()
        return
    }
    val context = LocalContext.current
    fun granted() = ContextCompat.checkSelfPermission(context, ACCESS_LOCAL_NETWORK) == PackageManager.PERMISSION_GRANTED
    var allowed by remember { mutableStateOf(granted()) }
    var asked by remember { mutableStateOf(false) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
        allowed = ok
        asked = true
    }
    LaunchedEffect(Unit) { if (!allowed) launcher.launch(ACCESS_LOCAL_NETWORK) }
    // Coming back from the app's settings page.
    LifecycleResumeEffect(Unit) {
        allowed = granted()
        onPauseOrDispose { }
    }

    if (allowed) {
        content()
        return
    }
    Box(Modifier.fillMaxSize().background(Notch.Black)) {
        GlowBackdrop(active = false)
        Column(
            Modifier.fillMaxSize().safeDrawingPadding().padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterVertically),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            LinkIllustration(active = false)
            Text("Allow local network access", style = MaterialTheme.typography.headlineSmall, color = Notch.PrimaryText, textAlign = TextAlign.Center)
            Text(
                "Notch Link finds and talks to your PC over your Wi-Fi. Android asks for the Nearby devices permission for that. " +
                    "Nothing leaves your home network.",
                style = MaterialTheme.typography.bodyLarge, color = Notch.SecondaryText, textAlign = TextAlign.Center,
            )
            PillButton("Allow", onClick = { launcher.launch(ACCESS_LOCAL_NETWORK) }, modifier = Modifier.fillMaxWidth().padding(top = 12.dp))
            if (asked) {
                PillButton("Open app settings", style = PillStyle.Quiet, modifier = Modifier.fillMaxWidth(), onClick = {
                    context.startActivity(
                        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    )
                })
            }
        }
    }
}
