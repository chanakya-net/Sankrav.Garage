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

@Dao
internal interface OutboxDao {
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
            "WHERE substr(owner_key, 1, length(:prefix)) = :prefix GROUP BY state",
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

    @Query(
        "SELECT * FROM outbox_items WHERE owner_key = :owner AND member_id = :member AND state = 'WAITING' " +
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
            "FROM outbox_items WHERE owner_key = :owner AND member_id = :member AND state IN ('WAITING', 'UPLOADING')",
    )
    suspend fun next(
        owner: String,
        member: String,
    ): Long?
}
