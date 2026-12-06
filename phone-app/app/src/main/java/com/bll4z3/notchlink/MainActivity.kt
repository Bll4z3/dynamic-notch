package com.bll4z3.notchlink

import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import com.bll4z3.notchlink.ui.DebugScreen
import com.bll4z3.notchlink.ui.LinkViewModel
import com.bll4z3.notchlink.ui.PairScreen
import com.bll4z3.notchlink.ui.theme.NotchLinkTheme

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            NotchLinkTheme {
                Scaffold(modifier = Modifier.fillMaxSize()) { innerPadding ->
                    LocalNetworkGate(Modifier.padding(innerPadding)) { gateModifier ->
                        val vm: LinkViewModel = viewModel()
                        // Search and reconnect only while the screen is in front (mDNS costs battery); Phase 6's
                        // foreground service keeps the link up in the background.
                        LifecycleResumeEffect(Unit) {
                            vm.resume()
                            onPauseOrDispose { vm.pause() }
                        }
                        val loaded by vm.loaded.collectAsStateWithLifecycle()
                        val paired by vm.paired.collectAsStateWithLifecycle()
                        val pc = paired
                        when {
                            !loaded -> Unit // reading the pairing (a moment at start-up)
                            pc == null -> PairScreen(vm, gateModifier)
                            else -> {
                                // Just paired (or re-paired): start keeping the link up.
                                LaunchedEffect(pc.pcId, pc.token) { vm.resume() }
                                DebugScreen(vm, pc, gateModifier)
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

@Composable
private fun LocalNetworkGate(modifier: Modifier, content: @Composable (Modifier) -> Unit) {
    if (!needsLocalNetworkPermission) {
        content(modifier)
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
        content(modifier)
        return
    }
    Column(modifier.fillMaxSize().padding(24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Text("Allow local network access", style = MaterialTheme.typography.titleLarge)
        Text(
            "Notch Link finds and talks to your PC over your Wi-Fi. Android asks for the Nearby devices permission for that. " +
                "Nothing leaves your home network.",
        )
        Button(onClick = { launcher.launch(ACCESS_LOCAL_NETWORK) }) { Text("Allow") }
        if (asked) {
            OutlinedButton(onClick = {
                context.startActivity(
                    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                )
            }) { Text("Open app settings") }
        }
    }
}
