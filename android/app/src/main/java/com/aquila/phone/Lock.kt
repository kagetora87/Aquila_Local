package com.aquila.phone

import android.content.Context
import android.util.Base64
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.PBEKeySpec

/**
 * The app lock: after the app was closed or left alone for 15 minutes, it asks for the fingerprint, face or phone PIN
 * (or, on a phone with no screen lock, an Aquila PIN, kept only as a salted hash).
 */
object Lock {
    const val AFTER_MS = 15 * 60 * 1000L
    private const val PREFS = "aquila-lock"

    private fun prefs(c: Context) = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun enabled(c: Context) = prefs(c).getBoolean("enabled", true)

    fun setEnabled(c: Context, on: Boolean) = prefs(c).edit().putBoolean("enabled", on).apply()

    fun lastActive(c: Context) = prefs(c).getLong("lastActive", 0L)

    fun touch(c: Context) = prefs(c).edit().putLong("lastActive", System.currentTimeMillis()).apply()

    fun hasPin(c: Context) = prefs(c).getString("pinHash", null) != null

    fun clearPin(c: Context) = prefs(c).edit().remove("pinHash").remove("pinSalt").remove("fails").remove("failAt").apply()

    fun setPin(c: Context, pin: String) {
        val salt = ByteArray(16).also { SecureRandom().nextBytes(it) }
        prefs(c).edit()
            .putString("pinSalt", Base64.encodeToString(salt, Base64.NO_WRAP))
            .putString("pinHash", Base64.encodeToString(hash(pin, salt), Base64.NO_WRAP))
            .putInt("fails", 0)
            .apply()
    }

    /** How long to wait before another try (after 5 wrong PINs: 30 seconds, doubling). */
    fun waitMs(c: Context): Long {
        val fails = prefs(c).getInt("fails", 0)
        if (fails < 5) return 0
        val wait = 30_000L shl minOf(fails - 5, 6)
        return maxOf(0L, prefs(c).getLong("failAt", 0L) + wait - System.currentTimeMillis())
    }

    fun checkPin(c: Context, pin: String): Boolean {
        val p = prefs(c)
        val salt = p.getString("pinSalt", null) ?: return false
        val want = p.getString("pinHash", null) ?: return false
        val ok = MessageDigest.isEqual(hash(pin, Base64.decode(salt, Base64.NO_WRAP)), Base64.decode(want, Base64.NO_WRAP))
        if (ok) p.edit().putInt("fails", 0).apply() else p.edit().putInt("fails", p.getInt("fails", 0) + 1).putLong("failAt", System.currentTimeMillis()).apply()
        return ok
    }

    private fun hash(pin: String, salt: ByteArray): ByteArray =
        SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(PBEKeySpec(pin.toCharArray(), salt, 120_000, 256)).encoded
}
