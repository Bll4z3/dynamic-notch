package com.bll4z3.notchlink.link

import java.net.URLDecoder

/**
 * The pairing QR code's contents (protocol.md §7):
 * `notchlink://pair?v=1&pcId=…&name=…&ips=192.168.1.20,10.0.0.5&port=52525&fp=<64 hex>&code=K7QM-4XPA&exp=<unix ms>`
 */
data class PairingLink(
    val version: Int,
    val pcId: String,
    val pcName: String,
    val ips: List<String>,
    val port: Int,
    /** The PC certificate's SHA-256, 64 lowercase hex characters. */
    val fingerprint: String,
    val code: String,
    val expiresAt: Long,
) {
    val expired: Boolean get() = System.currentTimeMillis() > expiresAt

    companion object {
        /** Parses a scanned or pasted link. Returns the link, or an error message to show. */
        fun parse(text: String?): Result<PairingLink> {
            val s = text?.trim().orEmpty()
            val prefix = "notchlink://pair?"
            if (!s.startsWith(prefix, ignoreCase = true)) return fail("That isn't a Notch Link pairing code. Scan the QR code in the notch's Settings ▸ Notch Link.")
            val q = s.substring(prefix.length).split('&').mapNotNull { part ->
                val i = part.indexOf('=')
                if (i <= 0) null else part.substring(0, i) to URLDecoder.decode(part.substring(i + 1), "UTF-8")
            }.toMap()
            val fp = q["fp"]?.lowercase().orEmpty()
            val ips = q["ips"].orEmpty().split(',').map { it.trim() }.filter { it.isNotEmpty() }
            val port = q["port"]?.toIntOrNull() ?: 0
            val code = q["code"].orEmpty()
            return when {
                !Regex("^[0-9a-f]{64}$").matches(fp) -> fail("The pairing code is damaged (bad fingerprint). Make a new one on the PC.")
                ips.isEmpty() -> fail("The PC isn't on a network (the pairing code has no address).")
                port !in 1..65535 -> fail("The pairing code is damaged (bad port).")
                code.isBlank() -> fail("The pairing code is damaged (no code).")
                q["pcId"].isNullOrBlank() -> fail("The pairing code is damaged (no PC id).")
                else -> Result.success(
                    PairingLink(
                        version = q["v"]?.toIntOrNull() ?: 1,
                        pcId = q["pcId"]!!,
                        pcName = q["name"]?.takeIf { it.isNotBlank() } ?: "PC",
                        ips = ips,
                        port = port,
                        fingerprint = fp,
                        code = code,
                        expiresAt = q["exp"]?.toLongOrNull() ?: Long.MAX_VALUE,
                    ),
                )
            }
        }

        private fun fail(message: String) = Result.failure<PairingLink>(IllegalArgumentException(message))
    }
}
