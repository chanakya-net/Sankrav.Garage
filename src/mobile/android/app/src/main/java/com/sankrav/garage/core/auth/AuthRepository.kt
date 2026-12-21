package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.AccountBootstrap
import com.sankrav.garage.core.api.AppComplete
import com.sankrav.garage.core.api.AppCompleted
import com.sankrav.garage.core.api.AppStart
import com.sankrav.garage.core.api.AppStarted
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.api.jsonOf
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.Serializable
import java.net.URI
import java.net.URISyntaxException
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Clock
import java.time.Duration
import java.util.Base64
import java.util.UUID

@Serializable
private data class PendingLogin(
    val attempt: String,
    val verifier: String,
    val installationId: String,
    val expires: Long,
    val shared: Boolean,
    val previousSession: String?,
    val owner: OwnerAction? = null,
) {
    override fun toString() = "PendingLogin"
}

/** One process-wide writer. The browser only ever gets the Garage attempt URL. */
internal class AuthRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val store: SecretStore,
    host: String,
    private val scope: CoroutineScope,
    private val clock: Clock = Clock.systemUTC(),
) {
    private val mutex = Mutex()
    private val origin = "https://$host"
    private var expiry: Job? = null
    val paused get() = session.paused
    val pendingLogout get() = session.pendingLogout

    suspend fun resume() = session.resume()

    suspend fun shared(): Boolean = store.read(SHARED) == "true"

    suspend fun shared(value: Boolean) =
        mutex.withLock {
            clear()
            if (value) session.enableSharedPhone() else store.write(SHARED, "false")
        }

    /** Resolve on demand so simply receiving an unsolicited link never initiates a network request. */
    suspend fun portal(): String {
        store.read(PORTAL)?.let { return validatePortal(it) }
        val address = validatePortal(api.get<AccountBootstrap>("identity/bootstrap", null).accountPortal)
        store.write(PORTAL, address)
        return address
    }

    /** A second tap must not replace an attempt waiting for its tab to open or for its return. */
    suspend fun beginOwner(owner: OwnerAction): String? =
        mutex.withLock {
            val prior = store.read(PENDING)?.let { api.decode<PendingLogin>(it) }
            if (prior?.owner != null && prior.expires > clock.millis()) return null
            if ((owner.workshopId != null || owner.requestKey != null) && session.userId != owner.userId) throw StaleScope()
            startLocked(false, owner)
        }

    suspend fun start(
        forceFresh: Boolean,
        owner: OwnerAction? = null,
    ): String = mutex.withLock { startLocked(forceFresh, owner) }

    private suspend fun startLocked(
        forceFresh: Boolean,
        owner: OwnerAction?,
    ): String {
        clear()
        val shared = shared()
        val previous = session.loginId
        if (owner != null && previous != null && session.userId != owner.userId) throw StaleScope()
        val installation = installation(store)
        val verifier = encode(ByteArray(RANDOM_BYTES).also { SecureRandom().nextBytes(it) })
        val challenge = encode(MessageDigest.getInstance("SHA-256").digest(verifier.encodeToByteArray()))
        val needsNewSession = session.signOuts.beforeLogin()
        val request = AppStart(challenge, installation, shared || forceFresh || needsNewSession, shared, requireMfa = owner != null)
        val reply = api.send<AppStarted>(Verb.Post, "identity/app/start", null, jsonOf(request)).value
        if (!reply.attempt.matches(TOKEN) || reply.signInUrl != "$origin/app-sign-in?attempt=${reply.attempt}") throw ProtocolFailure()
        if (!reply.expiresAt.isAfter(clock.instant()) || previous != session.loginId) throw ProtocolFailure()
        store.write(PORTAL, validatePortal(reply.accountPortal))
        val deadline = minOf(reply.expiresAt, clock.instant().plusSeconds(MAX_AGE))
        val pending = PendingLogin(reply.attempt, verifier, installation, deadline.toEpochMilli(), shared, previous, owner)
        store.write(PENDING, garageJson.encodeToString(PendingLogin.serializer(), pending))
        expiry = expireAfter(Duration.between(clock.instant(), deadline), owner)
        return reply.signInUrl
    }

    /** Retain only a one-shot message after expiry. The verifier and action must not survive the deadline. */
    private fun expireAfter(
        remaining: Duration,
        owner: OwnerAction?,
    ) = scope.launch {
        delay(remaining.toMillis() + 1)
        try {
            mutex.withLock {
                if (store.read(PENDING) == null) return@withLock
                store.write(PENDING, "")
                owner?.let { store.write(EXPIRED, it.retryMessage()) }
            }
        } catch (_: StorageFailure) {
            // The local deadline is also enforced before every exchange.
        }
    }

    private fun OwnerAction.retryMessage() =
        when {
            requestKey != null -> "owner-retry"
            workshopId != null && session.state.value is SessionState.Active -> "switch-cancelled"
            else -> "restart"
        }

    private suspend fun takeExpired(): String? {
        val message = store.read(EXPIRED) ?: return null
        store.write(EXPIRED, "")
        return message
    }

    fun code(link: String?): String? =
        link
            ?.removePrefix("$origin/app-return/android#")
            ?.takeIf { it != link && it.matches(TOKEN) }

    /** A cold link waits for normal restore. Spend locally before the one-shot network exchange, even on a lost reply. */
    suspend fun complete(
        code: String,
        guide: (suspend (OwnerAction) -> Unit)? = null,
    ): String? {
        session.state.first { it != SessionState.Restoring }
        val current = session.loginId
        val digest = encode(MessageDigest.getInstance("SHA-256").digest(code.encodeToByteArray()))
        val pending =
            mutex.withLock {
                val raw = store.read(PENDING) ?: return takeExpired()
                val login = api.decode<PendingLogin>(raw)
                // Re-delivery of the initial return must not spend the follow-up MFA attempt.
                if (login.owner?.priorReturnDigest == digest) return null
                clear()
                login
            }
        // Cold restore may have no credentials. Explicit logout erases PENDING, a new family supersedes the attempt.
        if (current != null && pending.previousSession != current) return "restart"
        if (current == null && session.state.value !is SessionState.SignedOut) return "restart"
        if (!validAttempt(pending, code)) return pending.owner?.retryMessage()
        val body = AppComplete(pending.attempt, code, pending.verifier, pending.installationId)
        val result = api.send<AppCompleted>(Verb.Post, "identity/app/complete", null, jsonOf(body)).value
        return accept(result, pending, current, digest, guide)
    }

    private suspend fun validAttempt(
        pending: PendingLogin,
        code: String,
    ): Boolean =
        pending.expires > clock.millis() && code.matches(TOKEN) &&
            pending.shared == shared() && pending.installationId == store.read(INSTALLATION)

    private suspend fun accept(
        result: AppCompleted,
        pending: PendingLogin,
        current: String?,
        digest: String,
        guide: (suspend (OwnerAction) -> Unit)?,
    ): String? {
        if (pending.expires <= clock.millis()) return pending.owner?.retryMessage() ?: "restart"
        if (result.outcome == "second-factor-needed" && pending.owner == null && !result.userId.isNullOrBlank() && guide != null) {
            guide(OwnerAction(result.userId, priorReturnDigest = digest))
            return null
        }
        if (result.outcome == "signed-in") {
            val credentials = result.session ?: throw ProtocolFailure()
            return install(credentials, pending, current)
        }
        return result.outcome
    }

    private suspend fun install(
        credentials: AuthSessionResponse,
        pending: PendingLogin,
        current: String?,
    ): String {
        val owner = pending.owner
        if (owner != null && !owner.matches(credentials)) return "access-denied"
        if (pending.installationId != store.read(INSTALLATION)) return "restart"
        val action =
            if (owner?.requestKey != null && credentials.workshops.isNotEmpty()) {
                // A membership appeared while Account was open. Use the returned scope instead of creating a second workshop.
                store.write(WorkshopRepository.OWNER_DRAFT, "")
                null
            } else {
                owner
            }
        session.install(credentials, remember = !pending.shared, expectedLogin = current.orEmpty(), ownerAction = action)
        return "signed-in"
    }

    suspend fun cancel(): String? =
        mutex.withLock {
            val raw = store.read(PENDING) ?: return takeExpired()
            clear()
            api.decode<PendingLogin>(raw).owner?.retryMessage()
        }

    private suspend fun clear() {
        expiry?.cancel()
        expiry = null
        store.write(PENDING, "")
        store.write(EXPIRED, "")
    }

    private fun validatePortal(value: String): String {
        val uri =
            try {
                URI(value)
            } catch (_: URISyntaxException) {
                throw ProtocolFailure()
            }
        if (uri.scheme != "https" || uri.host == null || uri.rawUserInfo != null || uri.rawQuery != null ||
            uri.rawFragment != null || uri.path !in setOf("", "/")
        ) {
            throw ProtocolFailure()
        }
        return value.removeSuffix("/")
    }

    private fun encode(bytes: ByteArray) = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

    companion object {
        const val SHARED = "garage-shared"
        const val PENDING = "garage-login"
        const val EXPIRED = "garage-login-expired"
        private const val PORTAL = "garage-portal"
        const val INSTALLATION = "garage-installation"

        suspend fun installation(store: SecretStore): String =
            store.read(INSTALLATION) ?: UUID.randomUUID().toString().also { store.write(INSTALLATION, it) }

        private const val RANDOM_BYTES = 32
        private const val MAX_AGE = 300L
        private val TOKEN = Regex("[A-Za-z0-9_-]{43}")
    }
}
