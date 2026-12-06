package com.bll4z3.notchlink.link

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import android.util.Log
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import com.bll4z3.notchlink.protocol.ProtocolJson
import kotlinx.coroutines.flow.first
import kotlinx.serialization.Serializable
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** The paired PC, as the phone remembers it (protocol.md §7). [token] is the secret; the whole record is encrypted. */
@Serializable
data class PairedPc(
    val pcId: String,
    val pcName: String,
    /** The PC certificate's SHA-256 (64 hex): the only certificate this phone trusts for it. */
    val fingerprint: String,
    val port: Int,
    /** The IPs from the pairing QR code, best first. */
    val ips: List<String>,
    /** The last address that worked, tried first next time. */
    val lastIp: String? = null,
    val token: String,
)

private val Context.pairingStore by preferencesDataStore(name = "notch_link_pairing")

/**
 * Keeps the [PairedPc] record in DataStore, encrypted with AES-256-GCM under a key that lives in the Android Keystore
 * (it never leaves the phone's secure hardware, can't be exported, and isn't in backups). Jetpack's
 * EncryptedSharedPreferences is deprecated, so this does the same job with the platform APIs directly.
 * If the key is gone (app data restored onto another phone, or the Keystore reset), the record can't be read and the
 * phone is simply unpaired.
 */
class SecureStore(private val context: Context) {
    private val record = stringPreferencesKey("paired_pc")

    suspend fun load(): PairedPc? {
        val blob = context.pairingStore.data.first()[record] ?: return null
        return try {
            ProtocolJson.decodeFromString(PairedPc.serializer(), decrypt(blob))
        } catch (e: Exception) {
            Log.w(TAG, "Can't read the pairing (new phone or Keystore reset): treating as unpaired", e)
            clear()
            null
        }
    }

    suspend fun save(pc: PairedPc) {
        val blob = encrypt(ProtocolJson.encodeToString(PairedPc.serializer(), pc))
        context.pairingStore.edit { it[record] = blob }
    }

    suspend fun clear() {
        context.pairingStore.edit { it.remove(record) }
    }

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance(KEYSTORE).apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE)
        gen.init(
            KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return gen.generateKey()
    }

    /** base64(iv ‖ ciphertext+tag). The Keystore picks a fresh random IV for every encryption. */
    private fun encrypt(plain: String): String {
        val cipher = Cipher.getInstance(TRANSFORMATION).apply { init(Cipher.ENCRYPT_MODE, key()) }
        val out = cipher.iv + cipher.doFinal(plain.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(out, Base64.NO_WRAP)
    }

    private fun decrypt(blob: String): String {
        val bytes = Base64.decode(blob, Base64.NO_WRAP)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes, 0, IV_BYTES))
        return String(cipher.doFinal(bytes, IV_BYTES, bytes.size - IV_BYTES), Charsets.UTF_8)
    }

    private companion object {
        const val TAG = "NotchLink.Store"
        const val KEYSTORE = "AndroidKeyStore"
        const val ALIAS = "notchlink_pairing_key"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val IV_BYTES = 12
    }
}
