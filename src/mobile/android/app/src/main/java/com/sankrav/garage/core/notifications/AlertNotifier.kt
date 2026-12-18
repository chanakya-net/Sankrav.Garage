package com.sankrav.garage.core.notifications

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import com.sankrav.garage.R

/** A notification tap: which alert, for which binding. Both are random identifiers, never job details. */
internal data class AlertTap(
    val bindingId: String,
    val alertId: String,
)

/** Where validated alerts are shown. The Android implementation is [AlertNotifier]. */
internal interface AlertSink {
    fun enabled(): Boolean

    fun show(tap: AlertTap)

    fun cancelAll()
}

/**
 * Generic, private notifications. The text never names a customer, vehicle or job; the lock screen shows only that
 * something needs attention. Every alert notification is cancelled when the workspace ends.
 */
internal class AlertNotifier(
    private val context: Context,
) : AlertSink {
    private val manager = context.getSystemService(NotificationManager::class.java)

    fun createChannels() {
        val approvals =
            NotificationChannel(APPROVALS, context.getString(R.string.notification_channel_approvals), NotificationManager.IMPORTANCE_HIGH)
        approvals.lockscreenVisibility = Notification.VISIBILITY_PRIVATE
        val uploads =
            NotificationChannel(UPLOADS, context.getString(R.string.notification_channel_uploads), NotificationManager.IMPORTANCE_LOW)
        manager.createNotificationChannels(listOf(approvals, uploads))
    }

    override fun enabled() = manager.areNotificationsEnabled()

    fun showing(alertId: String) = manager.activeNotifications.any { it.tag == TAG && it.id == alertId.hashCode() }

    override fun show(tap: AlertTap) {
        if (!enabled() || showing(tap.alertId)) return
        val open =
            Intent(ACTION_OPEN_ALERT)
                .setClassName(context, MAIN_ACTIVITY)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                .putExtra(EXTRA_BINDING, tap.bindingId)
                .putExtra(EXTRA_ALERT, tap.alertId)
        val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val pending = PendingIntent.getActivity(context, tap.alertId.hashCode(), open, flags)
        val title = context.getString(R.string.notification_alert_title)
        val public =
            Notification
                .Builder(context, APPROVALS)
                .setSmallIcon(R.drawable.ic_notifications)
                .setContentTitle(context.getString(R.string.app_name))
                .build()
        val notification =
            Notification
                .Builder(context, APPROVALS)
                .setSmallIcon(R.drawable.ic_notifications)
                .setContentTitle(title)
                .setContentText(context.getString(R.string.notification_alert_body))
                .setCategory(Notification.CATEGORY_MESSAGE)
                .setVisibility(Notification.VISIBILITY_PRIVATE)
                .setPublicVersion(public)
                .setContentIntent(pending)
                .setAutoCancel(true)
                .build()
        manager.notify(TAG, tap.alertId.hashCode(), notification)
    }

    override fun cancelAll() {
        manager.activeNotifications.filter { it.tag == TAG }.forEach { manager.cancel(TAG, it.id) }
    }

    companion object {
        const val APPROVALS = "garage_approvals"
        const val UPLOADS = "garage_uploads"
        const val ACTION_OPEN_ALERT = "com.sankrav.garage.action.OPEN_ALERT"
        const val EXTRA_BINDING = "bindingId"
        const val EXTRA_ALERT = "alertId"
        private const val TAG = "alert"
        private const val MAIN_ACTIVITY = "com.sankrav.garage.MainActivity"

        /** Reads a tap from an intent this app created; anything malformed is ignored. */
        fun tapOf(intent: Intent?): AlertTap? =
            intent?.let { tapOf(it.action, it.flags, it.getStringExtra(EXTRA_BINDING), it.getStringExtra(EXTRA_ALERT)) }

        /**
         * A tap is routed once. Reopening the task from Recents replays the intent that started it, marked as launched
         * from history; that replay is not a new tap.
         */
        fun tapOf(
            action: String?,
            flags: Int,
            binding: String?,
            alert: String?,
        ): AlertTap? {
            if (action != ACTION_OPEN_ALERT || flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return null
            if (binding == null || alert == null) return null
            return AlertTap(binding, alert).takeIf { PushRegistration.ID.matches(binding) && PushRegistration.ID.matches(alert) }
        }
    }
}
