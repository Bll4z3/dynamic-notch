package com.bll4z3.notchlink.update

import android.net.Uri
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.data.AppSettings
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import java.util.concurrent.TimeUnit

/** A newer Notch Link on GitHub: its version, the APK to download (null if the release has none) and its page. */
data class UpdateInfo(val version: String, val apkUrl: String?, val pageUrl: String) {
    /** What "Download" opens: the APK itself when the release carries one, else the release page. */
    val downloadUrl: String get() = apkUrl ?: pageUrl
}

sealed interface UpdateState {
    data object Idle : UpdateState
    data object Checking : UpdateState
    data object UpToDate : UpdateState
    data class Available(val info: UpdateInfo) : UpdateState
    data class Failed(val reason: String) : UpdateState
}

/**
 * Checks GitHub (the same releases the PC app updates from) for a newer Notch Link: automatically once a day while the
 * app or its background connection runs (Settings ▸ Updates can turn that off), and whenever "Check for updates" is
 * pressed. A newer version is announced once with a notification ([announce]); tapping it, or "Download" in Settings,
 * opens the APK's download in the browser, and Android installs it over this one (same signing key, so chats and pairing
 * stay). Anonymous requests only: nothing about the phone is sent.
 */
class UpdateChecker(
    private val settings: AppSettings,
    private val scope: CoroutineScope,
    private val announce: (UpdateInfo) -> Unit,
) {
    private val _state = MutableStateFlow<UpdateState>(UpdateState.Idle)
    val state: StateFlow<UpdateState> = _state.asStateFlow()

    private val client = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .build()
    private val json = Json { ignoreUnknownKeys = true }
    private val lock = Mutex()
    private var started = false

    /** Starts the daily automatic check (once per process). */
    fun start() {
        if (started) return
        started = true
        scope.launch {
            delay(FIRST_CHECK_DELAY_MS) // let the app settle first
            while (true) {
                val due = settings.lastUpdateCheck + CHECK_INTERVAL_MS - System.currentTimeMillis()
                if (due <= 0) {
                    if (settings.autoCheckUpdates.value) check(manual = false)
                    delay(RETRY_MS)
                } else delay(minOf(due, RETRY_MS))
            }
        }
    }

    /** Checks now. [manual]: from "Check for updates" (always shows the result; announces even a known version). */
    suspend fun check(manual: Boolean) = lock.withLock {
        _state.value = UpdateState.Checking
        val result = withContext(Dispatchers.IO) { runCatching { fetchLatest() } }
        settings.lastUpdateCheck = System.currentTimeMillis()
        result.fold(
            onSuccess = { info ->
                if (info == null || !isNewer(info.version, BuildConfig.VERSION_NAME)) {
                    _state.value = UpdateState.UpToDate
                } else {
                    _state.value = UpdateState.Available(info)
                    if (manual || settings.lastAnnouncedUpdate != info.version) {
                        settings.lastAnnouncedUpdate = info.version
                        // A manual check shows it in Settings already; dev builds (versionName "1.0") never nag.
                        if (!manual && BuildConfig.VERSION_NAME != DEV_VERSION) announce(info)
                    }
                }
            },
            onFailure = {
                _state.value = if (manual) UpdateState.Failed("Couldn't reach GitHub. Check your connection.") else UpdateState.Idle
            },
        )
    }

    /** The latest published release, or null when there's none / it can't be read. */
    private fun fetchLatest(): UpdateInfo? {
        val request = Request.Builder()
            .url("https://api.github.com/repos/$REPO/releases/latest")
            .header("Accept", "application/vnd.github+json")
            .header("User-Agent", "NotchLink-Android")
            .build()
        client.newCall(request).execute().use { res ->
            if (res.code == 404) return null
            if (!res.isSuccessful) error("HTTP ${res.code}")
            val root = json.parseToJsonElement(res.body?.string() ?: return null).jsonObject
            return parse(root)
        }
    }

    private fun parse(root: JsonObject): UpdateInfo? {
        if (root["draft"]?.jsonPrimitive?.booleanOrNull == true) return null
        val tag = root["tag_name"]?.jsonPrimitive?.content ?: return null
        val version = tag.trimStart('v', 'V').substringBefore('-')
        if (parseVersion(version) == null) return null
        val page = root["html_url"]?.jsonPrimitive?.content?.takeIf(::isTrusted) ?: "https://github.com/$REPO/releases/latest"
        val apk = root["assets"]?.jsonArray?.firstNotNullOfOrNull { a ->
            val o = a.jsonObject
            val name = o["name"]?.jsonPrimitive?.content ?: return@firstNotNullOfOrNull null
            val url = o["browser_download_url"]?.jsonPrimitive?.content ?: return@firstNotNullOfOrNull null
            url.takeIf { name.startsWith("NotchLink", ignoreCase = true) && name.endsWith(".apk", ignoreCase = true) && isTrusted(it) }
        }
        return UpdateInfo(version, apk, page)
    }

    companion object {
        const val REPO = "Bll4z3/dynamic-notch"
        private const val CHECK_INTERVAL_MS = 24L * 60 * 60 * 1000
        private const val RETRY_MS = 6L * 60 * 60 * 1000
        private const val FIRST_CHECK_DELAY_MS = 20_000L
        private const val DEV_VERSION = "1.0" // a build without -PappVersion

        /** Only GitHub's own hosts are ever opened. */
        fun isTrusted(url: String): Boolean {
            val uri = runCatching { Uri.parse(url) }.getOrNull() ?: return false
            val host = uri.host?.lowercase() ?: return false
            return uri.scheme == "https" && (host == "github.com" || host.endsWith(".githubusercontent.com"))
        }

        fun parseVersion(v: String): List<Int>? =
            v.split('.').takeIf { it.size in 2..3 }?.map { it.toIntOrNull() ?: return null }?.let { if (it.size == 2) it + 0 else it }

        /** True when [latest] is a higher x.y.z than [current] (a dev build's "1.0" counts as older than any release). */
        fun isNewer(latest: String, current: String): Boolean {
            val a = parseVersion(latest) ?: return false
            val b = parseVersion(current) ?: return true
            for (i in 0..2) if (a[i] != b[i]) return a[i] > b[i]
            return false
        }
    }
}
