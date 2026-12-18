package com.sankrav.garage

import android.content.SharedPreferences
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.auth.Credentials
import com.sankrav.garage.core.notifications.AlertSink
import com.sankrav.garage.core.notifications.AlertTap
import com.sankrav.garage.core.notifications.PushTokens
import com.sankrav.garage.core.notifications.PushUnavailable
import kotlinx.coroutines.CompletableDeferred
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList

internal const val ALERT_1 = "a1000000-0000-0000-0000-000000000001"
internal const val ALERT_2 = "a2000000-0000-0000-0000-000000000002"

internal fun alertJson(
    id: String,
    read: Boolean = false,
): String {
    val readAt = if (read) "\"2026-12-17T00:00:00Z\"" else "null"
    return """
        {"id":"$id","jobId":"$JOB_ID","jobNumber":"J-0042","registration":"MH12AB1234","kind":"ApprovalAnswered",
        "approvedCount":1,"declinedCount":0,"createdAt":"2026-12-16T04:30:00Z","readAt":$readAt}
        """.trimIndent()
}

internal fun alertsJson(vararg alerts: Pair<String, Boolean>): String {
    val unread = alerts.count { !it.second }
    val rows = alerts.joinToString(",") { alertJson(it.first, it.second) }
    return """{"unreadCount":$unread,"alerts":[$rows]}"""
}

/** The outgoing credentials a revocation receives: only the bearer and the account matter to push. */
internal fun outgoingOf(
    access: String,
    userId: String = USER,
) = Credentials(access, Instant.EPOCH, "refresh", Instant.EPOCH, "session", StaffUser(userId, "Test"), null, emptyList(), false, 0)

/** A map-backed SharedPreferences whose writes are visible at once, like apply() within one process. */
internal class MapPreferences : SharedPreferences {
    val values = ConcurrentHashMap<String, Any>()

    override fun getAll(): Map<String, *> = values.toMap()

    override fun getString(
        key: String,
        defValue: String?,
    ) = values[key] as? String ?: defValue

    override fun getStringSet(
        key: String,
        defValues: Set<String>?,
    ) = defValues

    override fun getInt(
        key: String,
        defValue: Int,
    ) = values[key] as? Int ?: defValue

    override fun getLong(
        key: String,
        defValue: Long,
    ) = values[key] as? Long ?: defValue

    override fun getFloat(
        key: String,
        defValue: Float,
    ) = values[key] as? Float ?: defValue

    override fun getBoolean(
        key: String,
        defValue: Boolean,
    ) = values[key] as? Boolean ?: defValue

    override fun contains(key: String) = values.containsKey(key)

    override fun edit(): SharedPreferences.Editor = Editor()

    override fun registerOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener) = Unit

    override fun unregisterOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener) = Unit

    private inner class Editor : SharedPreferences.Editor {
        private val puts = HashMap<String, Any>()
        private val removes = HashSet<String>()
        private var clear = false

        override fun putString(
            key: String,
            value: String?,
        ) = apply { if (value == null) removes += key else puts[key] = value }

        override fun putStringSet(
            key: String,
            values: Set<String>?,
        ) = this

        override fun putInt(
            key: String,
            value: Int,
        ) = apply { puts[key] = value }

        override fun putLong(
            key: String,
            value: Long,
        ) = apply { puts[key] = value }

        override fun putFloat(
            key: String,
            value: Float,
        ) = apply { puts[key] = value }

        override fun putBoolean(
            key: String,
            value: Boolean,
        ) = apply { puts[key] = value }

        override fun remove(key: String) = apply { removes += key }

        override fun clear() = apply { clear = true }

        override fun commit(): Boolean {
            if (clear) values.clear()
            removes.forEach { values.remove(it) }
            values.putAll(puts)
            return true
        }

        override fun apply() {
            commit()
        }
    }
}

internal class FakeTokens(
    override val configured: Boolean = true,
    var token: String? = "fcm-token-1",
) : PushTokens {
    @Volatile
    var deleted = 0

    @Volatile
    var forgotten = 0

    /** Called with each token handed out, as FCM reports it back through onRegistered. */
    @Volatile
    var echo: (String) -> Unit = {}

    /** When set, unregistering waits on it, like Google Play services without a network. */
    @Volatile
    var unregister: CompletableDeferred<Unit>? = null

    override suspend fun token(): String {
        val current = token ?: throw PushUnavailable()
        echo(current)
        return current
    }

    override fun forget() {
        forgotten++
    }

    override suspend fun delete() {
        unregister?.await()
        deleted++
    }
}

internal class FakeSink(
    var enabled: Boolean = true,
) : AlertSink {
    val shown = CopyOnWriteArrayList<AlertTap>()
    var cancelled = 0

    override fun enabled() = enabled

    override fun show(tap: AlertTap) {
        shown += tap
    }

    override fun cancelAll() {
        cancelled++
    }
}
