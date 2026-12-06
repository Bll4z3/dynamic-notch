package com.bll4z3.notchlink.ui

import android.content.Context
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.link.LinkState
import com.google.mlkit.common.MlKitException
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning

/**
 * "Pair with PC": scan the QR code from the notch's Settings ▸ Notch Link with Google's code scanner (Play services
 * draws the camera UI, so this app needs no camera permission), then wait while the notch asks "Allow this phone?".
 * Debug builds also take a pasted pairing link and an extra address, for the emulator. Deliberately plain; Phase 6
 * styles it.
 */
@Composable
fun PairScreen(vm: LinkViewModel, modifier: Modifier = Modifier) {
    val state by vm.state.collectAsStateWithLifecycle()
    val notice by vm.notice.collectAsStateWithLifecycle()
    val context = LocalContext.current
    var error by remember { mutableStateOf<String?>(null) }
    val pairing = state as? LinkState.Pairing

    Column(
        modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()).padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text("Notch Link", style = MaterialTheme.typography.titleLarge)
        Text(
            "Pair this phone with your PC. On the PC, open the notch's Settings ▸ Notch Link ▸ Pair a phone, then scan the QR code.",
            style = MaterialTheme.typography.bodyMedium,
        )
        notice?.let { Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }

        if (pairing != null) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                Text(
                    if (pairing.waitingForUser) "Look at your PC: click Allow in the notch to pair with ${pairing.pcName}."
                    else "Connecting to ${pairing.pcName}…",
                )
            }
            OutlinedButton(onClick = vm::disconnect) { Text("Cancel") }
        } else {
            Button(onClick = { scanPairingCode(context, onResult = { error = vm.pair(it) }, onError = { error = it }) }) {
                Text("Pair with PC")
            }
        }

        val failure = (state as? LinkState.PairFailed)?.reason ?: (state as? LinkState.Disconnected)?.reason?.takeIf { pairing == null && error == null }
        (error ?: failure)?.let { Text(it, color = MaterialTheme.colorScheme.error) }

        if (BuildConfig.DEBUG && pairing == null) {
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            DebugPasteLink(onPair = { link, host -> error = vm.pair(link, host) })
        }
    }
}

/** Debug builds: paste the link from Settings ▸ Notch Link ▸ Copy pairing link (the emulator can't scan). */
@Composable
private fun DebugPasteLink(onPair: (String, String?) -> Unit) {
    var link by rememberSaveable { mutableStateOf("") }
    var host by rememberSaveable { mutableStateOf("") }
    Text("Debug: paste a pairing link", style = MaterialTheme.typography.titleSmall)
    OutlinedTextField(
        value = link, onValueChange = { link = it }, label = { Text("notchlink://pair?…") },
        modifier = Modifier.fillMaxWidth(), maxLines = 4,
    )
    OutlinedTextField(
        value = host, onValueChange = { host = it }, singleLine = true,
        label = { Text("Try this address first (optional)") }, placeholder = { Text("10.0.2.2 on the emulator") },
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri), modifier = Modifier.fillMaxWidth(),
    )
    Spacer(Modifier.height(4.dp))
    Button(onClick = { onPair(link, host.ifBlank { null }) }, enabled = link.isNotBlank()) { Text("Pair") }
}

/** Opens Google's code scanner for one QR code. [onResult] gets its text; [onError] a message to show. */
fun scanPairingCode(context: Context, onResult: (String?) -> Unit, onError: (String) -> Unit) {
    val options = GmsBarcodeScannerOptions.Builder()
        .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
        .enableAutoZoom()
        .build()
    GmsBarcodeScanning.getClient(context, options).startScan()
        .addOnSuccessListener { onResult(it.rawValue) }
        .addOnCanceledListener { }
        .addOnFailureListener { e ->
            onError(
                if ((e as? MlKitException)?.errorCode == MlKitException.UNAVAILABLE)
                    "The scanner is still being downloaded by Google Play services. Try again in a moment."
                else "Couldn't open the scanner: ${e.message ?: e.javaClass.simpleName}",
            )
        }
}
