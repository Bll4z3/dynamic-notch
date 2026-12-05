package com.bll4z3.notchlink.link

import android.content.Context
import android.os.Build
import android.provider.Settings
import androidx.core.content.edit
import java.util.UUID

/**
 * This phone's identity in the protocol: a deviceId made once and kept (protocol.md, hello), and a display name
 * (the name set in Settings ▸ About phone, e.g. "Ayaan's S24", falling back to the model).
 * Also remembers the last address typed in by hand.
 */
class DeviceIdentity(context: Context) {
    private val prefs = context.getSharedPreferences("notch_link", Context.MODE_PRIVATE)
    private val resolver = context.contentResolver

    val deviceId: String =
        prefs.getString(KEY_DEVICE_ID, null) ?: UUID.randomUUID().toString().also { id -> prefs.edit { putString(KEY_DEVICE_ID, id) } }

    val deviceName: String
        get() = runCatching { Settings.Global.getString(resolver, Settings.Global.DEVICE_NAME) }.getOrNull()
            ?.takeIf { it.isNotBlank() } ?: Build.MODEL

    val model: String get() = Build.MODEL

    var lastManualAddress: String
        get() = prefs.getString(KEY_LAST_ADDRESS, "") ?: ""
        set(value) = prefs.edit { putString(KEY_LAST_ADDRESS, value) }

    private companion object {
        const val KEY_DEVICE_ID = "device_id"
        const val KEY_LAST_ADDRESS = "last_manual_address"
    }
}
