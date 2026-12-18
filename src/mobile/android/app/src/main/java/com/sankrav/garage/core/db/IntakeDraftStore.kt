package com.sankrav.garage.core.db

import com.sankrav.garage.core.api.JobIntakeDto
import com.sankrav.garage.core.api.OpenJobRequest
import com.sankrav.garage.core.money.MoneyMath
import java.time.Clock
import java.time.Instant
import java.time.LocalDate
import java.util.UUID

/** One editable intake per account, workshop and membership. [requestKey] is minted once and reused on retries. */
internal data class IntakeDraft(
    val scope: MemberScope,
    val requestKey: String,
    val customerId: String? = null,
    val customerName: String? = null,
    val customerPhone: String? = null,
    val vehicleId: String? = null,
    val registrationNumber: String? = null,
    val makeModel: String? = null,
    val lastOdometerKm: Int? = null,
    val odometerKm: Int? = null,
    val fuelLevel: Int? = null,
    val complaint: String? = null,
    val requestedWork: String? = null,
    val belongings: String? = null,
    val existingDamage: String? = null,
    val expectedHandover: LocalDate? = null,
    val updatedAt: Instant = Instant.EPOCH,
    val estimate: String = "",
) {
    val photoTarget: String get() = "intake:$requestKey:$vehicleId"

    /** The POST jobs body, or null until the vehicle and estimate are ready. Blank text is omitted. */
    fun toOpenJobRequest(): OpenJobRequest? {
        val customer = customerId ?: return null
        val vehicle = vehicleId ?: return null
        val amount = MoneyMath.parseRupees(estimate) ?: return null
        val intake =
            JobIntakeDto(
                odometerKm,
                fuelLevel,
                complaint.clean(),
                requestedWork.clean(),
                belongings.clean(),
                existingDamage.clean(),
                amount,
            )
        return OpenJobRequest(requestKey, customer, vehicle, intake, expectedHandover)
    }

    private fun String?.clean() = this?.trim()?.takeIf { it.isNotEmpty() }
}

internal class IntakeDraftStore(
    private val drafts: IntakeDraftDao,
    private val operations: PendingOperationDao,
    private val clock: Clock = Clock.systemUTC(),
    private val newKey: () -> String = { UUID.randomUUID().toString() },
) {
    /** All methods throw [com.sankrav.garage.core.storage.StorageFailure] when the database fails. */
    suspend fun load(scope: MemberScope): IntakeDraft? = stored { drafts.find(scope.ownerKey, scope.memberId)?.toDraft(scope) }

    /** Restores the scope's draft or creates one with a fresh request key. */
    suspend fun open(scope: MemberScope): IntakeDraft = stored { load(scope) ?: create(scope, unresolvedKey(scope)) }

    /** True while the draft's request has an unresolved submission. Edits and Start over wait for reconciliation. */
    suspend fun isFrozen(draft: IntakeDraft): Boolean =
        stored { operations.find(draft.scope.ownerKey, draft.scope.memberId, draft.requestKey) != null }

    /**
     * Auto-saves an edit to the stored draft with the same request key. Returns false while its submission is
     * unresolved, and after the draft was retired or cleared, so a late save can never resurrect it.
     */
    suspend fun save(draft: IntakeDraft): Boolean =
        stored {
            val current = drafts.find(draft.scope.ownerKey, draft.scope.memberId)
            if (current?.requestKey != draft.requestKey || isFrozen(draft)) {
                false
            } else {
                drafts.upsert(draft.copy(updatedAt = clock.instant()).toEntity())
                true
            }
        }

    /** Discards the draft and mints a new key, or returns null while a submission is unresolved. */
    suspend fun startOver(scope: MemberScope): IntakeDraft? =
        stored {
            val current = load(scope)
            if (unresolvedKey(scope) != null) {
                null
            } else {
                current?.let { drafts.delete(scope.ownerKey, scope.memberId, it.requestKey) }
                create(scope)
            }
        }

    /**
     * The oldest unresolved Open job of the membership. Its key is reused instead of a fresh one, so a sign-out that
     * deleted the draft can never lead to a second job beside one that may already exist.
     */
    private suspend fun unresolvedKey(scope: MemberScope): String? =
        operations.list(scope.ownerKey, scope.memberId).firstOrNull { it.commandType == CommandType.OpenJob.name }?.operationId

    private suspend fun create(
        scope: MemberScope,
        key: String? = null,
    ): IntakeDraft {
        val draft = IntakeDraft(scope, key ?: newKey(), updatedAt = clock.instant())
        drafts.upsert(draft.toEntity())
        return draft
    }
}

/** The stored row for this draft. */
internal fun IntakeDraft.toEntity() =
    IntakeDraftEntity(
        scope.ownerKey,
        scope.memberId,
        requestKey,
        customerId,
        customerName,
        customerPhone,
        vehicleId,
        registrationNumber,
        makeModel,
        lastOdometerKm,
        odometerKm,
        fuelLevel,
        complaint,
        requestedWork,
        belongings,
        existingDamage,
        expectedHandover?.toString(),
        updatedAt.toEpochMilli(),
        estimate,
    )

private fun IntakeDraftEntity.toDraft(scope: MemberScope) =
    IntakeDraft(
        scope,
        requestKey,
        customerId,
        customerName,
        customerPhone,
        vehicleId,
        registrationNumber,
        makeModel,
        lastOdometerKm,
        odometerKm,
        fuelLevel,
        complaint,
        requestedWork,
        belongings,
        existingDamage,
        expectedHandover?.let(LocalDate::parse),
        Instant.ofEpochMilli(updatedAtEpochMs),
        estimate.orEmpty(),
    )
