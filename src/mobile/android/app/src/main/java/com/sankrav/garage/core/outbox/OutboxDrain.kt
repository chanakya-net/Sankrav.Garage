package com.sankrav.garage.core.outbox

import android.content.Context
import android.net.ConnectivityManager
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** A bounded run. Concurrent workers still cannot send the same claim or retire a newer claim. */
internal class OutboxDrain(
    context: Context,
    private val store: OutboxStore,
    private val sender: OutboxSender,
    private val files: OutboxFiles,
    private val events: MutableSharedFlow<OutboxEvent>,
) {
    private val network = context.getSystemService(ConnectivityManager::class.java)
    private val width = UploadWidth()
    private val lock = Mutex()

    suspend fun drain(workspace: Workspace) =
        lock.withLock {
            repeat(MAX_BATCHES) {
                val kbps = network.getNetworkCapabilities(network.activeNetwork)?.linkUpstreamBandwidthKbps ?: 0
                val limit = width.limit(network.isActiveNetworkMetered, kbps)
                val results = store.withClaims(workspace, limit) { batch(workspace, it) }
                if (results.isEmpty()) return@withLock
                results.filterNotNull().forEach { width.record(it.failure) }
            }
        }

    private suspend fun batch(
        workspace: Workspace,
        claims: List<OutboxItem>,
    ) = coroutineScope {
        claims.map { item -> async { deliver(workspace, item) } }.awaitAll()
    }

    /** A null receipt is a lost claim. It cannot count toward restoring upload concurrency. */
    private class Receipt(
        val failure: GarageFailure?,
    )

    private suspend fun deliver(
        workspace: Workspace,
        item: OutboxItem,
    ): Receipt? {
        val failure =
            try {
                val sent = sender.send(workspace, item) { store.owned(workspace, item.id) == item }
                if (!sent) return null
                null
            } catch (failure: GarageFailure) {
                failure
            }
        val blocked = failure is ApiFailure && failure.accessLost()
        val changed =
            when {
                blocked -> store.block(workspace, item.jobId, item)
                failure == null -> store.replace(workspace, item, null)
                else -> store.replace(workspace, item, item.afterFailure(failure, System.currentTimeMillis()))
            }
        if (!changed) return null
        if (failure == null) files.remove(item)
        val conflict = (failure as? ApiFailure)?.code in setOf("Photo.IdTaken", "Job.NoteIdTaken")
        if (blocked || failure == null || conflict) {
            events.emit(OutboxEvent(workspace.epoch, item.jobId, item.id, blocked))
        }
        return Receipt(failure)
    }

    private companion object {
        const val MAX_BATCHES = 2
    }
}
