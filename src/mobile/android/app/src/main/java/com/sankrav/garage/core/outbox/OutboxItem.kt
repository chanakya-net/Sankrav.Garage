package com.sankrav.garage.core.outbox

import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.Index
import androidx.room.PrimaryKey
import com.sankrav.garage.core.db.MemberScope

internal enum class OutboxType {
    NOTE,
    PHOTO,
}

internal enum class OutboxState {
    PREPARING,
    WAITING,
    UPLOADING,
    FAILED,
    BLOCKED,
}

@Entity(
    tableName = "outbox_items",
    indices = [
        Index("owner_key", "member_id", "job_id"),
        Index("owner_key", "member_id", "state", "created_at_epoch_ms"),
    ],
)
internal data class OutboxItem(
    @PrimaryKey val id: String,
    @ColumnInfo(name = "owner_key") val ownerKey: String,
    @ColumnInfo(name = "member_id") val memberId: String,
    @ColumnInfo(name = "job_id") val jobId: String,
    @ColumnInfo(name = "item_type") val itemType: OutboxType,
    val state: OutboxState,
    @ColumnInfo(name = "created_at_epoch_ms") val createdAtEpochMs: Long,
    @ColumnInfo(name = "claim_id") val claimId: String? = null,
    @ColumnInfo(name = "lease_until_epoch_ms") val leaseUntilEpochMs: Long? = null,
    @ColumnInfo(name = "attempt_count") val attemptCount: Int = 0,
    @ColumnInfo(name = "next_retry_at_epoch_ms") val nextRetryAtEpochMs: Long? = null,
    @ColumnInfo(name = "server_retry_at_epoch_ms") val serverRetryAtEpochMs: Long? = null,
    @ColumnInfo(name = "error_code") val errorCode: String? = null,
    @ColumnInfo(name = "note_body") val noteBody: String? = null,
    @ColumnInfo(name = "photo_kind") val photoKind: String? = null,
    @ColumnInfo(name = "photo_file_path") val photoFilePath: String? = null,
    @ColumnInfo(name = "preview_file_path") val previewFilePath: String? = null,
    @ColumnInfo(name = "sha256_hex") val sha256Hex: String? = null,
    val width: Int? = null,
    val height: Int? = null,
    val bytes: Int? = null,
    @ColumnInfo(name = "taken_at_iso") val takenAtIso: String? = null,
    @ColumnInfo(name = "taken_at_source") val takenAtSource: String? = null,
    val latitude: Double? = null,
    val longitude: Double? = null,
    @ColumnInfo(name = "accuracy_m") val accuracyM: Double? = null,
    @ColumnInfo(name = "location_source") val locationSource: String? = null,
    val gallery: Boolean = false,
) {
    val canRetry: Boolean
        get() = state in setOf(OutboxState.FAILED, OutboxState.BLOCKED, OutboxState.WAITING) && errorCode !in RECAPTURE_OR_REVIEW

    fun eligibleForRetry(now: Long) = canRetry && (serverRetryAtEpochMs ?: 0) <= now

    fun belongsTo(scope: MemberScope) = scope.ownerKey == ownerKey && scope.memberId == memberId
}

private val RECAPTURE_OR_REVIEW =
    setOf(
        "Job.NoteIdTaken",
        "Photo.IdTaken",
        "Photo.InvalidFile",
        "Photo.InvalidEvidence",
        "Photo.MetadataPresent",
        "Photo.TooLarge",
        "Photo.FileMissing",
    )

internal data class OutboxEvent(
    val epoch: Long,
    val jobId: String,
    val id: String,
    val blocked: Boolean,
)
