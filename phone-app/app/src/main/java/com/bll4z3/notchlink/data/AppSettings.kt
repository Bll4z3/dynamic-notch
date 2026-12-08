package com.bll4z3.notchlink.data

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * The phone app's own settings (not secret, so plain SharedPreferences: the boot receiver reads them synchronously).
 */
class AppSettings(context: Context) {
    private val prefs = context.getSharedPreferences("notch_link_settings", Context.MODE_PRIVATE)

    private val _background = MutableStateFlow(prefs.getBoolean(KEY_BACKGROUND, true))
    private val _notifications = MutableStateFlow(prefs.getBoolean(KEY_NOTIFICATIONS, true))

    /** Keep the connection up in a foreground service while the app is closed (default on). */
    val background: StateFlow<Boolean> = _background.asStateFlow()

    /** Post a notification for each message from the PC (default on). */
    val notifications: StateFlow<Boolean> = _notifications.asStateFlow()

    fun setBackground(on: Boolean) {
        prefs.edit { putBoolean(KEY_BACKGROUND, on) }
        _background.value = on
    }

    fun setNotifications(on: Boolean) {
        prefs.edit { putBoolean(KEY_NOTIFICATIONS, on) }
        _notifications.value = on
    }

    /** The accent colour's preset id (the notch's ids: pink, red, orange… see ui/theme/Accent.kt). Default pink. */
    var accentPreset: String
        get() = prefs.getString(KEY_ACCENT, null) ?: "pink"
        set(value) = prefs.edit { putString(KEY_ACCENT, value) }

    /** The pcId the stored chat history belongs to; pairing with a different PC starts a fresh thread. */
    var historyPcId: String?
        get() = prefs.getString(KEY_HISTORY_PC, null)
        set(value) = prefs.edit { putString(KEY_HISTORY_PC, value) }

    /** True once the app has asked for the notification permission (asked once, then left to Settings). */
    var askedNotificationPermission: Boolean
        get() = prefs.getBoolean(KEY_ASKED_NOTIFY, false)
        set(value) = prefs.edit { putBoolean(KEY_ASKED_NOTIFY, value) }

    /** Android 8–9: true once the app has asked for the storage permission (files from the PC go to Download/Notch Link). */
    var askedStoragePermission: Boolean
        get() = prefs.getBoolean(KEY_ASKED_STORAGE, false)
        set(value) = prefs.edit { putBoolean(KEY_ASKED_STORAGE, value) }

    private val _autoCheckUpdates = MutableStateFlow(prefs.getBoolean(KEY_AUTO_UPDATES, true))

    /** Check GitHub for a newer Notch Link once a day and notify (default on; Settings ▸ Updates). */
    val autoCheckUpdates: StateFlow<Boolean> = _autoCheckUpdates.asStateFlow()

    fun setAutoCheckUpdates(on: Boolean) {
        prefs.edit { putBoolean(KEY_AUTO_UPDATES, on) }
        _autoCheckUpdates.value = on
    }

    /** When GitHub was last asked about updates (epoch ms; 0 = never). */
    var lastUpdateCheck: Long
        get() = prefs.getLong(KEY_LAST_UPDATE_CHECK, 0)
        set(value) = prefs.edit { putLong(KEY_LAST_UPDATE_CHECK, value) }

    /** The newest version already announced with a notification (each version is announced once). */
    var lastAnnouncedUpdate: String?
        get() = prefs.getString(KEY_LAST_ANNOUNCED, null)
        set(value) = prefs.edit { putString(KEY_LAST_ANNOUNCED, value) }

    private companion object {
        const val KEY_AUTO_UPDATES = "auto_check_updates"
        const val KEY_LAST_UPDATE_CHECK = "last_update_check"
        const val KEY_LAST_ANNOUNCED = "last_announced_update"
        const val KEY_ASKED_STORAGE = "asked_storage_permission"
        const val KEY_ACCENT = "accent_preset"
        const val KEY_BACKGROUND = "background"
        const val KEY_NOTIFICATIONS = "notifications"
        const val KEY_HISTORY_PC = "history_pc_id"
        const val KEY_ASKED_NOTIFY = "asked_notification_permission"
    }
}
