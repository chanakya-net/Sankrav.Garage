package com.sankrav.garage.core.outbox

import androidx.room.Dao
import androidx.room.Delete
import androidx.room.Insert
import androidx.room.Query
import androidx.room.Update
import kotlinx.coroutines.flow.Flow

internal data class StateCount(
    val state: OutboxState,
    val total: Int,
)

/** The same rows as [awaitsAnswer], whatever their time. */
private const val UNANSWERED =
    "item_type = 'PHOTO' AND state = 'WAITING' AND attempt_count = 0 AND server_retry_at_epoch_ms IS NULL"

@Dao
internal interface OutboxDao {
    /** A draft was never sent, so its only retry time is a wait for an answer. That ends when the job is saved. */
    @Query(
        "UPDATE outbox_items SET job_id = :job, next_retry_at_epoch_ms = NULL WHERE owner_key = :owner AND member_id = :member " +
            "AND job_id = :target AND item_type = 'PHOTO' AND job_id LIKE 'intake:%'",
    )
    suspend fun attach(
        owner: String,
        member: String,
        target: String,
        job: String,
    ): Int

    // Drafts disappear on sign-out or Start over. A frozen request still owns its photos across sign-out.
    @Query(
        "SELECT * FROM outbox_items AS o WHERE o.job_id LIKE 'intake:%' " +
            "AND NOT EXISTS (SELECT 1 FROM intake_drafts d WHERE d.owner_key=o.owner_key AND d.member_id=o.member_id " +
            "AND o.job_id='intake:' || d.request_key || ':' || d.vehicle_id) " +
            "AND NOT EXISTS (SELECT 1 FROM pending_operations p WHERE p.owner_key=o.owner_key AND p.member_id=o.member_id " +
            "AND o.job_id LIKE 'intake:' || p.operation_id || ':%')",
    )
    suspend fun orphanDrafts(): List<OutboxItem>

    @Insert
    suspend fun insert(item: OutboxItem)

    @Update
    suspend fun update(item: OutboxItem)

    @Delete
    suspend fun delete(item: OutboxItem)

    @Query(
        "DELETE FROM outbox_items WHERE id = :id AND owner_key = :owner AND member_id = :member " +
            "AND state = 'PREPARING' AND item_type = 'PHOTO'",
    )
    suspend fun abandon(
        id: String,
        owner: String,
        member: String,
    ): Int

    @Query("SELECT * FROM outbox_items WHERE id = :id")
    suspend fun find(id: String): OutboxItem?

    @Query("SELECT * FROM outbox_items WHERE owner_key = :owner AND member_id = :member ORDER BY created_at_epoch_ms, rowid")
    fun observe(
        owner: String,
        member: String,
    ): Flow<List<OutboxItem>>

    @Query(
        "SELECT state, COUNT(*) AS total FROM outbox_items " +
            "WHERE substr(owner_key, 1, length(:prefix)) = :prefix AND job_id NOT LIKE 'intake:%' GROUP BY state",
    )
    suspend fun counts(prefix: String): List<StateCount>

    @Query("SELECT * FROM outbox_items WHERE item_type = 'PHOTO'")
    suspend fun photos(): List<OutboxItem>

    /**
     * A PREPARING row is a capture still being written or encoded. Its writer abandons or finishes it, and a
     * finished photo for a revoked job is blocked when the server refuses it, so no phantom row without input remains.
     */
    @Query(
        "UPDATE outbox_items SET state = 'BLOCKED', claim_id = NULL, lease_until_epoch_ms = NULL " +
            "WHERE owner_key = :owner AND member_id = :member AND job_id = :job AND state != 'PREPARING'",
    )
    suspend fun block(
        owner: String,
        member: String,
        job: String,
    )

    @Query(
        "UPDATE outbox_items SET state = 'WAITING', claim_id = NULL, lease_until_epoch_ms = NULL " +
            "WHERE state = 'UPLOADING' AND (lease_until_epoch_ms <= :now OR lease_until_epoch_ms IS NULL)",
    )
    suspend fun reclaim(now: Long)

    @Query(
        "UPDATE outbox_items SET state = 'WAITING', claim_id = NULL, lease_until_epoch_ms = NULL " +
            "WHERE state = 'UPLOADING' AND owner_key = :owner AND member_id = :member AND claim_id IN (:claims)",
    )
    suspend fun release(
        owner: String,
        member: String,
        claims: List<String>,
    )

    /** Ends the wait for an answer. A photo that failed before, or that the server asked to send later, keeps its time. */
    @Query("UPDATE outbox_items SET next_retry_at_epoch_ms = NULL WHERE id = :id AND $UNANSWERED")
    suspend fun endWait(id: String)

    /** After a restart nobody can be asked any more. */
    @Query("UPDATE outbox_items SET next_retry_at_epoch_ms = NULL WHERE $UNANSWERED")
    suspend fun endWaits()

    @Query(
        "SELECT * FROM outbox_items WHERE owner_key = :owner AND member_id = :member AND state = 'WAITING' " +
            "AND job_id NOT LIKE 'intake:%' " +
            "AND COALESCE(next_retry_at_epoch_ms, 0) <= :now ORDER BY created_at_epoch_ms, rowid LIMIT :limit",
    )
    suspend fun due(
        owner: String,
        member: String,
        now: Long,
        limit: Int,
    ): List<OutboxItem>

    @Query(
        "SELECT MIN(CASE WHEN state = 'UPLOADING' THEN lease_until_epoch_ms ELSE COALESCE(next_retry_at_epoch_ms, 0) END) " +
            "FROM outbox_items WHERE owner_key = :owner AND member_id = :member AND state IN ('WAITING', 'UPLOADING') " +
            "AND job_id NOT LIKE 'intake:%'",
    )
    suspend fun next(
        owner: String,
        member: String,
    ): Long?
}
