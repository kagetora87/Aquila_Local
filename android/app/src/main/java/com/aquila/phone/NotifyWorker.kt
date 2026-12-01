package com.aquila.phone

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import org.json.JSONObject
import java.util.concurrent.TimeUnit

/**
 * Every 15 minutes (the most often Android allows for background checks), asks Aquila what's new: messages from your
 * companions you haven't read, things they left you in the Playground, and album comments. Each becomes a notification.
 */
class NotifyWorker(context: Context, params: WorkerParameters) : Worker(context, params) {

    override fun doWork(): Result {
        val ctx = applicationContext
        val pairing = Link.load(ctx) ?: return Result.success()
        val prefs = ctx.getSharedPreferences("aquila", Context.MODE_PRIVATE)
        if (prefs.getBoolean("foreground", false)) {
            // The app is open: the screen shows what's new already. Just move the marker on.
            prefs.edit().putLong("since", System.currentTimeMillis()).apply()
            return Result.success()
        }
        val since = prefs.getLong("since", 0L)
        return try {
            val host = Link.find(ctx, pairing) ?: return Result.success()
            val body = Link.get(pairing, host, "/api/notify?since=$since") ?: return Result.success()
            val o = JSONObject(String(body))
            prefs.edit().putLong("since", o.optLong("now", System.currentTimeMillis())).apply()
            if (since == 0L) return Result.success()
            val items = o.optJSONArray("items") ?: return Result.success()
            for (i in 0 until items.length()) {
                show(ctx, pairing, host, items.getJSONObject(i))
            }
            Result.success()
        } catch (e: NotPaired) {
            Result.success()
        } catch (e: Exception) {
            Result.success()
        }
    }

    private fun show(ctx: Context, pairing: Pairing, host: String, item: JSONObject) {
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(ctx, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        channel(ctx)
        val go = when (item.optString("kind")) {
            "message" -> "#/chat/" + item.optString("chatId")
            "playground" -> "#/drop/" + item.optString("dropId")
            "album" -> "#/album/" + item.optString("albumId")
            "feed" -> "#/post/" + item.optString("postId")
            else -> "#/chats"
        }
        val open = Intent(ctx, MainActivity::class.java).putExtra("go", go).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val key = item.optString("chatId").ifEmpty { item.optString("dropId") }.ifEmpty { item.optString("albumId") }.ifEmpty { item.optString("postId") }.ifEmpty { go }
        val pending = PendingIntent.getActivity(ctx, key.hashCode(), open, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val builder = NotificationCompat.Builder(ctx, CHANNEL)
            // With the app lock on, the lock screen shows only that something came, not what it says.
            .setVisibility(if (Lock.enabled(ctx)) NotificationCompat.VISIBILITY_PRIVATE else NotificationCompat.VISIBILITY_PUBLIC)
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle(item.optString("title"))
            .setContentText(item.optString("text"))
            .setStyle(NotificationCompat.BigTextStyle().bigText(item.optString("text")))
            .setContentIntent(pending)
            .setAutoCancel(true)
            .setColor(0xFF74E0C6.toInt())
        val picture = item.optString("picture")
        if (picture.startsWith("/f/")) {
            try {
                Link.get(pairing, host, picture)?.let { bytes -> BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.let { builder.setLargeIcon(it) } }
            } catch (e: Exception) {
            }
        }
        try {
            NotificationManagerCompat.from(ctx).notify(key.hashCode(), builder.build())
        } catch (e: SecurityException) {
        }
    }

    companion object {
        const val CHANNEL = "messages"

        fun channel(ctx: Context) {
            if (Build.VERSION.SDK_INT >= 26) {
                val nm = ctx.getSystemService(NotificationManager::class.java)
                if (nm.getNotificationChannel(CHANNEL) == null) {
                    nm.createNotificationChannel(NotificationChannel(CHANNEL, "Messages from your companions", NotificationManager.IMPORTANCE_HIGH))
                }
            }
        }

        fun schedule(ctx: Context) {
            val request = PeriodicWorkRequestBuilder<NotifyWorker>(15, TimeUnit.MINUTES)
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .build()
            WorkManager.getInstance(ctx).enqueueUniquePeriodicWork("aquila-notify", ExistingPeriodicWorkPolicy.KEEP, request)
        }
    }
}
