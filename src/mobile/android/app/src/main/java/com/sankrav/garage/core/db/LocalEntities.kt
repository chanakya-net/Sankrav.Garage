package com.sankrav.garage.core.db

import androidx.room.ColumnInfo
import androidx.room.Entity

@Entity(tableName = "intake_drafts", primaryKeys = ["owner_key", "member_id"])
internal data class IntakeDraftEntity(
    @ColumnInfo(name = "owner_key") val ownerKey: String,
    @ColumnInfo(name = "member_id") val memberId: String,
    @ColumnInfo(name = "request_key") val requestKey: String,
    @ColumnInfo(name = "customer_id") val customerId: String?,
    @ColumnInfo(name = "customer_name") val customerName: String?,
    @ColumnInfo(name = "customer_phone") val customerPhone: String?,
    @ColumnInfo(name = "vehicle_id") val vehicleId: String?,
    @ColumnInfo(name = "registration_number") val registrationNumber: String?,
    @ColumnInfo(name = "make_model") val makeModel: String?,
    @ColumnInfo(name = "last_odometer_km") val lastOdometerKm: Int?,
    @ColumnInfo(name = "odometer_km") val odometerKm: Int?,
    @ColumnInfo(name = "fuel_level") val fuelLevel: Int?,
    @ColumnInfo(name = "complaint") val complaint: String?,
    @ColumnInfo(name = "requested_work") val requestedWork: String?,
    @ColumnInfo(name = "belongings") val belongings: String?,
    @ColumnInfo(name = "existing_damage") val existingDamage: String?,
    @ColumnInfo(name = "expected_handover") val expectedHandover: String?,
    @ColumnInfo(name = "updated_at_epoch_ms") val updatedAtEpochMs: Long,
    @ColumnInfo(name = "estimate") val estimate: String? = null,
)

/** True once anything was chosen or typed. Untouched drafts are not worth a sign-out warning. */
internal val IntakeDraftEntity.edited: Boolean
    get() =
        customerId != null || vehicleId != null || odometerKm != null || fuelLevel != null || expectedHandover != null ||
            listOf(complaint, requestedWork, belongings, existingDamage).any { !it.isNullOrBlank() }

/** A keyed online command recorded before its first send. [payload] is the exact body, sealed at rest. */
@Entity(tableName = "pending_operations", primaryKeys = ["owner_key", "member_id", "operation_id"])
internal data class PendingOperationEntity(
    @ColumnInfo(name = "owner_key") val ownerKey: String,
    @ColumnInfo(name = "member_id") val memberId: String,
    @ColumnInfo(name = "operation_id") val operationId: String,
    @ColumnInfo(name = "command_type") val commandType: String,
    @ColumnInfo(name = "target_id") val targetId: String?,
    @ColumnInfo(name = "payload", typeAffinity = ColumnInfo.BLOB) val payload: ByteArray,
    @ColumnInfo(name = "submitted_at_epoch_ms") val submittedAtEpochMs: Long,
    @ColumnInfo(name = "state") val state: String,
)
