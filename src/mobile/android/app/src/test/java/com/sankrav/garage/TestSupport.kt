package com.sankrav.garage

import android.database.sqlite.SQLiteFullException
import com.sankrav.garage.core.db.IntakeDraftDao
import com.sankrav.garage.core.db.IntakeDraftEntity
import com.sankrav.garage.core.db.PendingOperationDao
import com.sankrav.garage.core.db.PendingOperationEntity
import com.sankrav.garage.core.db.Transactor
import com.sankrav.garage.core.storage.PayloadCipher
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList

/** In-memory SecretStore that records every write and can fail deletions, like a stuck file. */
internal class FakeSecretStore : SecretStore {
    val values = ConcurrentHashMap<String, String>()
    val writes = CopyOnWriteArrayList<Pair<String, String>>()

    @Volatile
    var failDeletes = false

    /** Fails every non-empty write, as a full or read-only disk would. */
    @Volatile
    var failWrites = false

    /** Accepts the pending-rotation marker but fails to store any credential, as a full disk might. */
    @Volatile
    var failCommits = false

    override suspend fun read(name: String): String? = values[name]

    override suspend fun write(
        name: String,
        value: String,
    ) {
        writes += name to value
        if (failWrites && value.isNotEmpty()) throw StorageFailure()
        if (failCommits && value.isNotEmpty() && !value.contains("\"pending\":true")) throw StorageFailure()
        if (value.isEmpty()) {
            if (failDeletes) throw StorageFailure()
            values.remove(name)
        } else {
            values[name] = value
        }
    }
}

/** Routes MockWebServer requests by "METHOD /path" so concurrent calls stay deterministic. */
internal class PathRoutes(
    private val handler: (RecordedRequest) -> MockResponse?,
) : Dispatcher() {
    val requests = CopyOnWriteArrayList<RecordedRequest>()

    override fun dispatch(request: RecordedRequest): MockResponse {
        requests += request
        return handler(request) ?: json(404, """{"code":"Test.Unrouted"}""")
    }

    fun count(route: String) = requests.count { route(it) == route }
}

internal fun route(request: RecordedRequest) = request.method + " " + request.url.encodedPath

internal fun json(
    status: Int,
    body: String,
): MockResponse =
    MockResponse
        .Builder()
        .code(status)
        .addHeader("Content-Type", "application/json")
        .body(body)
        .build()

internal fun empty(status: Int): MockResponse = MockResponse.Builder().code(status).build()

internal const val USER = "11111111-1111-1111-1111-111111111111"
internal const val WORKSHOP_A = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
internal const val WORKSHOP_B = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
internal const val MEMBER_A = "a0000000-0000-0000-0000-00000000000a"
internal const val MEMBER_B = "b0000000-0000-0000-0000-00000000000b"

private fun iso(instant: Instant) = DateTimeFormatter.ISO_OFFSET_DATE_TIME.format(instant.atOffset(ZoneOffset.UTC))

internal fun workshopJson(
    id: String,
    member: String,
    role: String = "Adviser",
) = """{"workshopId":"$id","name":"Garage $id","role":"$role","memberId":"$member"}"""

/** An AuthSessionResponse body for [USER] with memberships in workshops A and B. */
internal fun sessionJson(
    access: String,
    refresh: String,
    sessionId: String,
    active: String? = workshopJson(WORKSHOP_A, MEMBER_A),
    role: String = "Adviser",
): String {
    val now = Instant.now()
    val workshops = workshopJson(WORKSHOP_A, MEMBER_A, role) + "," + workshopJson(WORKSHOP_B, MEMBER_B)
    return """
        {"accessToken":"$access","refreshToken":"$refresh","expiresAt":"${iso(now.plusSeconds(900))}",
        "refreshTokenExpiresAt":"${iso(now.plusSeconds(1_209_600))}","sessionId":"$sessionId",
        "user":{"id":"$USER","displayName":"Asha","email":"asha@example.test","emailVerified":true},
        "activeWorkshop":${active ?: "null"},"workshops":[$workshops]}
        """.trimIndent()
}

internal class FakeDraftDao : IntakeDraftDao {
    val rows = ConcurrentHashMap<Pair<String, String>, IntakeDraftEntity>()

    /** Every call throws as Room does on a full disk. */
    @Volatile
    var failing = false

    override suspend fun find(
        ownerKey: String,
        memberId: String,
    ) = disk(failing) { rows[ownerKey to memberId] }

    override suspend fun upsert(draft: IntakeDraftEntity) =
        disk(failing) {
            rows[draft.ownerKey to draft.memberId] = draft
        }

    override suspend fun delete(
        ownerKey: String,
        memberId: String,
        requestKey: String,
    ): Int =
        disk(failing) {
            if (rows[ownerKey to memberId]?.requestKey == requestKey && rows.remove(ownerKey to memberId) != null) 1 else 0
        }

    override suspend fun deleteAccount(prefix: String): Int =
        disk(failing) {
            val keys = rows.keys.filter { it.first.startsWith(prefix) }
            keys.forEach(rows::remove)
            keys.size
        }

    override suspend fun listAccount(prefix: String) = disk(failing) { rows.values.filter { it.ownerKey.startsWith(prefix) } }
}

internal class FakeOperationDao : PendingOperationDao {
    val rows = ConcurrentHashMap<Triple<String, String, String>, PendingOperationEntity>()

    /** Every call throws as Room does on a full disk. */
    @Volatile
    var failing = false

    override suspend fun find(
        ownerKey: String,
        memberId: String,
        operationId: String,
    ) = disk(failing) { rows[Triple(ownerKey, memberId, operationId)] }

    override suspend fun list(
        ownerKey: String,
        memberId: String,
    ) = disk(failing) { rows.values.filter { it.ownerKey == ownerKey && it.memberId == memberId }.sortedBy { it.submittedAtEpochMs } }

    override suspend fun insert(operation: PendingOperationEntity) =
        disk(failing) {
            val key = Triple(operation.ownerKey, operation.memberId, operation.operationId)
            check(rows.putIfAbsent(key, operation) == null) { "Duplicate operation" }
        }

    override suspend fun updateState(
        ownerKey: String,
        memberId: String,
        operationId: String,
        state: String,
    ): Int =
        disk(failing) {
            val key = Triple(ownerKey, memberId, operationId)
            val row = rows[key]
            if (row == null) {
                0
            } else {
                rows[key] = row.with(state)
                1
            }
        }

    override suspend fun moveAll(
        from: String,
        to: String,
    ): Int =
        disk(failing) {
            val matching = rows.filterValues { it.state == from }
            matching.forEach { (key, row) -> rows[key] = row.with(to) }
            matching.size
        }

    override suspend fun delete(
        ownerKey: String,
        memberId: String,
        operationId: String,
    ) = disk(failing) { if (rows.remove(Triple(ownerKey, memberId, operationId)) != null) 1 else 0 }

    override suspend fun countWork(prefix: String) =
        disk(failing) { rows.values.count { it.ownerKey.startsWith(prefix) && it.commandType != "OpenJob" } }

    override suspend fun countAccount(prefix: String) = disk(failing) { rows.keys.count { it.first.startsWith(prefix) } }

    private fun PendingOperationEntity.with(state: String) =
        PendingOperationEntity(ownerKey, memberId, operationId, commandType, targetId, payload, submittedAtEpochMs, state)
}

/** Runs blocks directly. [crashes] simulates process death at the commit boundary. */
internal class FakeTransactor : Transactor {
    @Volatile
    var crashes = false

    override suspend fun <R> transaction(block: suspend () -> R): R {
        if (crashes) throw SimulatedCrash()
        return block()
    }
}

internal class SimulatedCrash : RuntimeException("Simulated process death")

/** Reversible stand-in for the Keystore cipher that still proves the payload is not stored as plain text. */
internal class XorCipher : PayloadCipher {
    override fun seal(
        plain: ByteArray,
        associated: ByteArray,
    ) = ByteArray(plain.size) { (plain[it].toInt() xor MASK).toByte() }

    override fun open(
        sealed: ByteArray,
        associated: ByteArray,
    ) = seal(sealed, associated)

    private companion object {
        const val MASK = 0x5A
    }
}

internal fun <T> disk(
    failing: Boolean,
    block: () -> T,
): T {
    if (failing) throw SQLiteFullException("disk full")
    return block()
}
