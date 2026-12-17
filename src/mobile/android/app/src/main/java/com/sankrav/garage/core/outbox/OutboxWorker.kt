package com.sankrav.garage.core.outbox

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import androidx.work.await
import androidx.work.workDataOf
import com.sankrav.garage.GarageApplication
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.time.Instant
import java.util.concurrent.TimeUnit

private const val BUCKET = "bucket"
private const val ALARM = "alarm"

/** Session startup itself can attempt a restore. Only an already-locked session gets a retry on this wake-up. */
internal fun canAttemptRestore(
    previous: SessionState,
    locked: SessionState.Locked,
    now: Instant,
): Boolean = previous === locked && locked.reason == LockReason.Unavailable && locked.retryAt?.isAfter(now) != true

internal fun SessionState.Locked.futureDeadline(now: Instant): Instant? = retryAt?.takeIf { it.isAfter(now) }

/** A wake-up or restore callback drains now only when Room's earliest row is due, allowing for clock slack. */
internal fun drainDelay(
    due: Long,
    now: Long,
    alarm: Boolean,
): Long {
    val delay = (due - now).coerceAtLeast(0)
    return if (alarm && delay <= ALARM_SLACK_MS) 0L else delay
}

private const val ALARM_SLACK_MS = 1_000L

internal class OutboxWorker(
    context: Context,
    params: WorkerParameters,
) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result =
        withContext(Dispatchers.IO) {
            try {
                execute()
            } catch (_: StaleScope) {
                Result.success()
            } catch (_: StorageFailure) {
                Result.retry()
            }
        }

    private suspend fun execute(): Result {
        val bucket = inputData.getString(BUCKET) ?: return Result.failure()
        val services = (applicationContext as GarageApplication).services
        val session = services.session
        val previous = session.state.value
        services.start()
        val locked = session.state.value as? SessionState.Locked
        if (locked?.reason == LockReason.Unavailable) {
            if (canAttemptRestore(previous, locked, Instant.now())) session.retry()
            val restored = session.state.value as? SessionState.Locked
            if (restored?.reason == LockReason.Unavailable) {
                val deadline = restored.futureDeadline(Instant.now()) ?: return Result.retry()
                return if (services.outbox.deferRestore(bucket, deadline)) Result.success() else Result.retry()
            }
        }
        val workspace = (session.state.value as? SessionState.Active)?.workspace ?: return Result.success()
        if (workspace.scope.bucket() != bucket) return Result.success()
        services.outbox.runWorker(workspace, inputData.getBoolean(ALARM, false))
        return Result.success()
    }
}

/** An unfinished request under one unique work name. */
internal data class PendingRun(
    val state: WorkInfo.State,
    val nextScheduleTimeMillis: Long,
)

/**
 * How a new request joins the unique work [tasks]. null keeps what is queued. REPLACE cancels every request under
 * the name, so it is never used while one is RUNNING: a firing wake-up or a live send must not cancel its own run.
 */
internal fun schedulePolicy(
    tasks: List<PendingRun>,
    delay: Long,
    due: Long,
    now: Long,
): ExistingWorkPolicy? {
    if (tasks.isEmpty()) return ExistingWorkPolicy.KEEP
    val running = tasks.any { it.state == WorkInfo.State.RUNNING }
    if (delay > 0) {
        val earlier = tasks.any { it.state == WorkInfo.State.ENQUEUED && it.nextScheduleTimeMillis <= due + 1_000 }
        if (earlier) return null
        if (!running) return ExistingWorkPolicy.REPLACE
    } else {
        // WorkManager backs off interrupted requests even after cold-start recovery releases their Room claims.
        // Replace a delayed, idle drain only when Room has due work. Never interrupt a live send.
        val delayed = tasks.any { it.state == WorkInfo.State.ENQUEUED && it.nextScheduleTimeMillis > now + 1_000 }
        if (due <= now && delayed && !running) return ExistingWorkPolicy.REPLACE
    }
    // A running worker may already have made its final query. Append at most one follow-up, which reads Room again.
    return if (tasks.any { it.state != WorkInfo.State.RUNNING }) null else ExistingWorkPolicy.APPEND_OR_REPLACE
}

/**
 * The connected drain and its delayed wake-up have separate names. A new immediate note never waits behind
 * an older photo's server deadline. Room, not the WorkRequest, decides what is actually eligible.
 */
internal class OutboxScheduler(
    context: Context,
    private val store: OutboxStore,
) {
    private val manager by lazy { WorkManager.getInstance(context) }
    private val mutex = Mutex()

    suspend fun schedule(
        workspace: Workspace,
        alarm: Boolean = false,
    ) = mutex.withLock {
        store.check(workspace)
        val owner = workspace.scope
        val due = store.dao.next(owner.ownerKey, owner.memberId) ?: return@withLock
        val delay = drainDelay(due, System.currentTimeMillis(), alarm)
        val bucket = owner.bucket()
        val name = if (delay > 0) "wake-$bucket" else "outbox-$bucket"
        val tasks =
            manager
                .getWorkInfosForUniqueWorkFlow(name)
                .first()
                .filterNot { it.state.isFinished }
                .map { PendingRun(it.state, it.nextScheduleTimeMillis) }
        val policy = schedulePolicy(tasks, delay, due, System.currentTimeMillis()) ?: return@withLock
        val work =
            OneTimeWorkRequestBuilder<OutboxWorker>()
                .setInputData(workDataOf(BUCKET to bucket, ALARM to (delay > 0)))
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .setInitialDelay(delay, TimeUnit.MILLISECONDS)
                .build()
        store.check(workspace)
        manager.enqueueUniqueWork(name, policy, work).await()
    }

    /** Respect restore Retry-After directly instead of multiplying WorkManager's infrastructure backoff. */
    suspend fun deferRestore(
        bucket: String,
        deadline: Instant,
    ) = mutex.withLock {
        val name = "restore-$bucket"
        val pending = manager.getWorkInfosForUniqueWorkFlow(name).first().filterNot { it.state.isFinished }
        if (pending.any { it.state != WorkInfo.State.RUNNING }) return@withLock true
        val delay = deadline.toEpochMilli() - System.currentTimeMillis()
        if (delay <= 0) return@withLock false
        val work =
            OneTimeWorkRequestBuilder<OutboxWorker>()
                .setInputData(workDataOf(BUCKET to bucket, ALARM to true))
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .setInitialDelay(delay, TimeUnit.MILLISECONDS)
                .build()
        val policy = if (pending.isEmpty()) ExistingWorkPolicy.KEEP else ExistingWorkPolicy.APPEND_OR_REPLACE
        manager.enqueueUniqueWork(name, policy, work).await()
        true
    }

    suspend fun cancel(workspace: Workspace) =
        mutex.withLock {
            val bucket = workspace.scope.bucket()
            manager.cancelUniqueWork("outbox-$bucket").await()
            manager.cancelUniqueWork("wake-$bucket").await()
            manager.cancelUniqueWork("restore-$bucket").await()
            Unit
        }
}
