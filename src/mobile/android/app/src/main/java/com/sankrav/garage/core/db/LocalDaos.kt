package com.sankrav.garage.core.db

import androidx.room.Dao
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import androidx.room.Upsert

@Dao
internal interface IntakeDraftDao {
    @Query("SELECT * FROM intake_drafts WHERE owner_key = :ownerKey AND member_id = :memberId")
    suspend fun find(
        ownerKey: String,
        memberId: String,
    ): IntakeDraftEntity?

    @Upsert
    suspend fun upsert(draft: IntakeDraftEntity)

    @Query("DELETE FROM intake_drafts WHERE owner_key = :ownerKey AND member_id = :memberId AND request_key = :requestKey")
    suspend fun delete(
        ownerKey: String,
        memberId: String,
        requestKey: String,
    ): Int

    @Query("DELETE FROM intake_drafts WHERE substr(owner_key, 1, length(:prefix)) = :prefix")
    suspend fun deleteAccount(prefix: String): Int

    @Query("SELECT * FROM intake_drafts WHERE substr(owner_key, 1, length(:prefix)) = :prefix")
    suspend fun listAccount(prefix: String): List<IntakeDraftEntity>
}

@Dao
internal interface PendingOperationDao {
    @Query(
        "SELECT * FROM pending_operations WHERE owner_key = :ownerKey AND member_id = :memberId AND operation_id = :operationId",
    )
    suspend fun find(
        ownerKey: String,
        memberId: String,
        operationId: String,
    ): PendingOperationEntity?

    @Query("SELECT * FROM pending_operations WHERE owner_key = :ownerKey AND member_id = :memberId ORDER BY submitted_at_epoch_ms")
    suspend fun list(
        ownerKey: String,
        memberId: String,
    ): List<PendingOperationEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insert(operation: PendingOperationEntity)

    @Query(
        "UPDATE pending_operations SET state = :state " +
            "WHERE owner_key = :ownerKey AND member_id = :memberId AND operation_id = :operationId",
    )
    suspend fun updateState(
        ownerKey: String,
        memberId: String,
        operationId: String,
        state: String,
    ): Int

    @Query("UPDATE pending_operations SET state = :to WHERE state = :from")
    suspend fun moveAll(
        from: String,
        to: String,
    ): Int

    @Query(
        "DELETE FROM pending_operations WHERE owner_key = :ownerKey AND member_id = :memberId AND operation_id = :operationId",
    )
    suspend fun delete(
        ownerKey: String,
        memberId: String,
        operationId: String,
    ): Int

    @Query("SELECT COUNT(*) FROM pending_operations WHERE substr(owner_key, 1, length(:prefix)) = :prefix")
    suspend fun countAccount(prefix: String): Int

    @Query("SELECT COUNT(*) FROM pending_operations WHERE substr(owner_key, 1, length(:prefix)) = :prefix AND command_type != 'OpenJob'")
    suspend fun countWork(prefix: String): Int
}
