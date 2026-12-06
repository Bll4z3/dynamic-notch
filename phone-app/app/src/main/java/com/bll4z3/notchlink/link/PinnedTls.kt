package com.bll4z3.notchlink.link

import okhttp3.OkHttpClient
import java.net.Socket
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.X509ExtendedTrustManager

/** The server's certificate isn't the one pinned at pairing (protocol.md §12). [seen] is its fingerprint. */
class PinMismatchException(val seen: String) : CertificateException("The PC's certificate doesn't match the paired one")

/**
 * TLS that trusts exactly one certificate: the PC's self-signed one, by the SHA-256 of its DER bytes (the fingerprint
 * from the pairing QR code). No CA chain, host name or expiry checks: the PC is reached by LAN IPs that change, and the
 * pin is stricter than any of those. Anything else fails the handshake, so nothing is ever sent to a server that
 * doesn't hold the PC's private key.
 */
object PinnedTls {
    fun client(base: OkHttpClient, fingerprint: String): OkHttpClient {
        val trust = PinningTrustManager(fingerprint)
        val tls = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), null) }
        return base.newBuilder()
            .sslSocketFactory(tls.socketFactory, trust)
            .hostnameVerifier { _, _ -> true } // the pin above is the identity check
            .build()
    }

    fun fingerprintOf(cert: X509Certificate): String =
        MessageDigest.getInstance("SHA-256").digest(cert.encoded).joinToString("") { "%02x".format(it) }

    private class PinningTrustManager(fingerprint: String) : X509ExtendedTrustManager() {
        private val pinned = fingerprint.lowercase().chunked(2).map { it.toInt(16).toByte() }.toByteArray()

        private fun check(chain: Array<out X509Certificate>?) {
            val leaf = chain?.firstOrNull() ?: throw CertificateException("No certificate")
            val digest = MessageDigest.getInstance("SHA-256").digest(leaf.encoded)
            if (!MessageDigest.isEqual(digest, pinned)) throw PinMismatchException(fingerprintOf(leaf))
        }

        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)

        // The phone is never a TLS server.
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException("Not a server")
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = throw CertificateException("Not a server")
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = throw CertificateException("Not a server")

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }
}
