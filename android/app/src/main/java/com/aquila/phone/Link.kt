package com.aquila.phone

import android.content.Context
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.net.URL
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.Callable
import java.util.concurrent.ExecutorCompletionService
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509TrustManager

/** What the phone learned from the QR code on the laptop: where Aquila is, its certificate, and the pairing key. */
data class Pairing(
    val name: String,
    val port: Int,
    val hosts: List<String>,
    val fingerprint: String,
    val token: String,
) {
    fun toJson(): String = JSONObject()
        .put("n", name).put("p", port).put("h", JSONArray(hosts)).put("f", fingerprint).put("t", token)
        .toString()

    companion object {
        /** Reads "aquila:<base64url JSON>" (the QR code), or null when it isn't one. */
        fun parse(code: String): Pairing? {
            val text = code.trim()
            if (!text.startsWith("aquila:")) return null
            return try {
                val json = String(Base64.decode(text.removePrefix("aquila:"), Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING), Charsets.UTF_8)
                fromJson(json)
            } catch (e: Exception) {
                null
            }
        }

        fun fromJson(json: String): Pairing? = try {
            val o = JSONObject(json)
            val h = o.getJSONArray("h")
            val hosts = (0 until h.length()).map { h.getString(it) }
            val p = Pairing(o.optString("n", "Aquila"), o.getInt("p"), hosts, o.getString("f").lowercase(), o.getString("t"))
            if (p.token.length < 20 || p.fingerprint.length != 64 || p.hosts.isEmpty()) null else p
        } catch (e: Exception) {
            null
        }
    }
}

object Link {
    private const val PREFS = "aquila"

    fun load(context: Context): Pairing? =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("pairing", null)?.let { Pairing.fromJson(it) }

    fun save(context: Context, pairing: Pairing) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putString("pairing", pairing.toJson())
            .remove("host")
            .apply()
    }

    fun forget(context: Context) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().remove("pairing").remove("host").apply()
    }

    fun lastHost(context: Context): String? = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("host", null)

    fun rememberHost(context: Context, host: String) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString("host", host).apply()
    }

    fun sha256(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

    /** Trusts exactly one certificate: the one whose fingerprint was in the QR code. */
    fun socketFactory(fingerprint: String): SSLSocketFactory {
        val trust = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                throw CertificateException("not used")
            }

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                val leaf = chain?.firstOrNull() ?: throw CertificateException("no certificate")
                if (sha256(leaf.encoded) != fingerprint) throw CertificateException("This isn't your Aquila (the certificate doesn't match).")
            }

            override fun getAcceptedIssuers(): Array<X509Certificate> = arrayOf()
        }
        val ctx = SSLContext.getInstance("TLS")
        ctx.init(null, arrayOf(trust), SecureRandom())
        return ctx.socketFactory
    }

    fun open(pairing: Pairing, host: String, path: String, timeoutMs: Int = 8000): HttpsURLConnection {
        val c = URL("https://${bracket(host)}:${pairing.port}$path").openConnection() as HttpsURLConnection
        c.sslSocketFactory = socketFactory(pairing.fingerprint)
        c.hostnameVerifier = javax.net.ssl.HostnameVerifier { _, _ -> true }
        c.connectTimeout = timeoutMs
        c.readTimeout = timeoutMs
        c.setRequestProperty("Authorization", "Bearer ${pairing.token}")
        return c
    }

    fun bracket(host: String) = if (host.contains(':')) "[$host]" else host

    /** GET a path and return the body, or null on any failure. 401 throws [NotPaired]. */
    fun get(pairing: Pairing, host: String, path: String, timeoutMs: Int = 8000): ByteArray? {
        var c: HttpsURLConnection? = null
        return try {
            c = open(pairing, host, path, timeoutMs)
            val code = c.responseCode
            if (code == 401) throw NotPaired()
            if (code !in 200..299) return null
            c.inputStream.use { input ->
                val out = ByteArrayOutputStream()
                input.copyTo(out)
                out.toByteArray()
            }
        } catch (e: NotPaired) {
            throw e
        } catch (e: Exception) {
            null
        } finally {
            c?.disconnect()
        }
    }

    /**
     * Finds the laptop: tries every address it knows at once (home Wi-Fi and Tailscale) and takes the first that answers
     * as Aquila. Returns null when none does (the laptop is off, or away from home without Tailscale).
     */
    fun find(context: Context, pairing: Pairing, timeoutMs: Int = 3500): String? {
        val order = (listOfNotNull(lastHost(context)) + pairing.hosts).distinct()
        val pool = Executors.newFixedThreadPool(order.size.coerceAtMost(6))
        try {
            val done = ExecutorCompletionService<String?>(pool)
            order.forEach { host ->
                done.submit(Callable {
                    try {
                        val body = get(pairing, host, "/ping", timeoutMs) ?: return@Callable null
                        if (JSONObject(String(body)).optString("app") == "aquila") host else null
                    } catch (e: Exception) {
                        null
                    }
                })
            }
            val deadline = System.currentTimeMillis() + timeoutMs + 1500
            repeat(order.size) {
                val left = deadline - System.currentTimeMillis()
                if (left <= 0) return null
                val f = done.poll(left, TimeUnit.MILLISECONDS) ?: return null
                val host = try { f.get() } catch (e: Exception) { null }
                if (host != null) {
                    rememberHost(context, host)
                    return host
                }
            }
            return null
        } finally {
            pool.shutdownNow()
        }
    }
}

class NotPaired : Exception("not paired")
