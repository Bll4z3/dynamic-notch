package com.bll4z3.notchlink.ui

import android.content.Context
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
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
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion
import com.google.mlkit.common.MlKitException
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import kotlinx.coroutines.delay

/**
 * "Pair with PC", in the notch's style: the PC ↔ phone illustration over the glow, then a white pill that opens
 * Google's code scanner (Play services draws the camera UI, so the app needs no camera permission). While the notch asks
 * "Allow this phone?" the illustration's dots run and the card says what to do. Debug builds also take a pasted pairing
 * link and an extra address, for the emulator.
 */
@Composable
fun PairScreen(vm: LinkViewModel, modifier: Modifier = Modifier) {
    val state by vm.state.collectAsStateWithLifecycle()
    val notice by vm.notice.collectAsStateWithLifecycle()
    val context = LocalContext.current
    var error by remember { mutableStateOf<String?>(null) }
    val pairing = state as? LinkState.Pairing

    Box(modifier.fillMaxSize().background(Notch.Black)) {
        GlowBackdrop(active = pairing != null)
        Column(
            Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding()
                .verticalScroll(rememberScrollState()).padding(horizontal = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Rise(0) { LinkIllustration(active = pairing != null, modifier = Modifier.padding(top = 72.dp)) }
            Rise(1) {
                Text(
                    "Notch Link", style = MaterialTheme.typography.displaySmall, color = Notch.PrimaryText,
                    modifier = Modifier.padding(top = 28.dp),
                )
            }
            Rise(2) {
                Text(
                    "Your phone, in your PC's notch. On the PC, open the notch's Settings ▸ Notch Link ▸ Pair a phone, then scan the QR code.",
                    style = MaterialTheme.typography.bodyLarge, color = Notch.SecondaryText, textAlign = TextAlign.Center,
                    modifier = Modifier.padding(top = Notch.S3),
                )
            }
            notice?.let {
                Text(it, style = MaterialTheme.typography.bodyMedium, color = Notch.TertiaryText, textAlign = TextAlign.Center, modifier = Modifier.padding(top = Notch.S3))
            }

            Rise(3) {
                AnimatedContent(
                    targetState = pairing,
                    transitionSpec = { (fadeIn(tween(220)) + scaleIn(NotchMotion.pop(), initialScale = 0.92f)) togetherWith fadeOut(tween(120)) },
                    contentKey = { it != null },
                    label = "pair state",
                    modifier = Modifier.padding(top = 32.dp),
                ) { p ->
                    if (p != null) {
                        NotchCard(Modifier.fillMaxWidth()) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp, color = Notch.Accent, trackColor = Notch.Track)
                                Text(
                                    if (p.waitingForUser) "Look at your PC and click Allow in the notch to pair with ${p.pcName}."
                                    else "Connecting to ${p.pcName}…",
                                    style = MaterialTheme.typography.bodyMedium, color = Notch.PrimaryText,
                                    modifier = Modifier.padding(start = Notch.S3),
                                )
                            }
                            PillButton("Cancel", onClick = vm::disconnect, style = PillStyle.Quiet, modifier = Modifier.padding(top = Notch.S3))
                        }
                    } else {
                        PillButton(
                            "Pair with PC",
                            onClick = { scanPairingCode(context, onResult = { error = vm.pair(it) }, onError = { error = it }) },
                            modifier = Modifier.fillMaxWidth(),
                        )
                    }
                }
            }

            val failure = (state as? LinkState.PairFailed)?.reason ?: (state as? LinkState.Disconnected)?.reason?.takeIf { pairing == null && error == null }
            val shownError = error ?: failure
            AnimatedVisibility(
                visible = shownError != null,
                enter = expandVertically(NotchMotion.morph()) + fadeIn(),
                exit = shrinkVertically(tween(200)) + fadeOut(),
            ) {
                Text(
                    shownError.orEmpty(), color = Notch.Danger, style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center,
                    modifier = Modifier.fillMaxWidth().padding(top = Notch.S3),
                )
            }

            if (BuildConfig.DEBUG && pairing == null) {
                Rise(4) { DebugPasteLink(onPair = { link, host -> error = vm.pair(link, host) }) }
            }
        }
    }
}

/** Fades and rises into place [index] steps after the screen appears. */
@Composable
private fun Rise(index: Int, content: @Composable () -> Unit) {
    val p = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        delay(60L + index * 70L)
        p.animateTo(1f, NotchMotion.arrive())
    }
    val rise = with(LocalDensity.current) { 18.dp.toPx() }
    Box(Modifier.graphicsLayer { alpha = p.value.coerceIn(0f, 1f); translationY = (1 - p.value) * rise }) { content() }
}

/** Debug builds: paste the link from Settings ▸ Notch Link ▸ Copy pairing link (the emulator can't scan). */
@Composable
private fun DebugPasteLink(onPair: (String, String?) -> Unit) {
    var link by rememberSaveable { mutableStateOf("") }
    var host by rememberSaveable { mutableStateOf("") }
    NotchCard(Modifier.fillMaxWidth().padding(top = 40.dp, bottom = Notch.S5)) {
        Text("Debug: paste a pairing link", style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText)
        Column(Modifier.padding(top = Notch.S3), verticalArrangement = Arrangement.spacedBy(Notch.S2)) {
            NotchTextField(
                value = link, onValueChange = { link = it }, placeholder = "notchlink://pair?…",
                singleLine = false, maxLines = 4, shape = RoundedCornerShape(Notch.RadiusSmall), modifier = Modifier.fillMaxWidth(),
            )
            NotchTextField(
                value = host, onValueChange = { host = it }, placeholder = "Try this address first (optional)",
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri), shape = RoundedCornerShape(Notch.RadiusSmall),
                modifier = Modifier.fillMaxWidth(),
            )
            PillButton("Pair", onClick = { onPair(link, host.ifBlank { null }) }, enabled = link.isNotBlank(), style = PillStyle.Quiet)
        }
    }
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
