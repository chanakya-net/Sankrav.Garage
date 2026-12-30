package com.sankrav.garage

import android.content.Context
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SignInCleanup
import com.sankrav.garage.core.auth.SignOutWorker
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.damage.DamageReview
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.IntakeSubmitter
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.RoomTransactor
import com.sankrav.garage.core.documents.PdfStore
import com.sankrav.garage.core.notifications.AlertNotifier
import com.sankrav.garage.core.notifications.FirebasePushTokens
import com.sankrav.garage.core.notifications.PushRegistration
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.photos.PhotoProcessor
import com.sankrav.garage.core.storage.AndroidSecretStore
import com.sankrav.garage.core.storage.KeystoreAead
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.withContext

/**
 * The process-wide service container. Plain constructor injection, no framework. Construction does no I/O:
 * the database, Keystore and HTTP clients are created on first use, and [start] runs on a background thread.
 */
internal class GarageServices(
    context: Context,
) {
    private val app = context.applicationContext
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val secrets by lazy { AndroidSecretStore(app) }
    private val database by lazy { GarageDatabase.open(app) }
    private val startup =
        ServiceStartup(
            scope,
            recover = {
                try {
                    journal.recoverInterrupted()
                } finally {
                    clearPdfs()
                    notifier.createChannels()
                    push.start()
                    outbox.start()
                }
            },
            restore = { session.restore() },
        )

    val api by lazy { GarageApi(BuildConfig.GARAGE_API, "SankravGarageAndroid/" + BuildConfig.VERSION_NAME) }
    val session by lazy {
        SessionCoordinator(api, secrets, scope, scheduleSignOut = { SignOutWorker.enqueue(app) }).apply {
            register(LocalDataCleanup(database.drafts(), database.operations()))
            register(pdfs)
            register(SignInCleanup(secrets))
        }
    }
    val damage by lazy { DamageDetector(app) }
    val damageReview by lazy { DamageReview(damage) }
    val photos by lazy { PhotoProcessor(app, damage, damageReview::confirmed) }
    val pdfs by lazy { PdfStore.create(app) }
    val notifier by lazy { AlertNotifier(app) }
    val push by lazy {
        PushRegistration(
            PushRegistration.preferences(app),
            api,
            session,
            FirebasePushTokens.create(app),
            notifier,
            scope,
        ).also { session.register(it) }
    }
    val alerts by lazy { AlertRepository(api, session) }
    val outbox by lazy {
        Outbox(app, database, session, api, scope).also {
            it.preparer = photos::prepare
            it.review = damageReview
            session.register(it)
        }
    }
    val auth by lazy { AuthRepository(api, session, secrets, BuildConfig.GARAGE_HOST, scope) }
    val workshops by lazy { WorkshopRepository(api, session, secrets) }
    val customers by lazy { CustomerRepository(api, session) }
    val jobs by lazy { JobRepository(api, session) }
    val drafts by lazy { IntakeDraftStore(database.drafts(), database.operations()) }
    val journal by lazy {
        OperationJournal(database.operations(), database.drafts(), KeystoreAead(JOURNAL_KEY), RoomTransactor(database))
    }
    val intake by lazy {
        IntakeSubmitter(
            jobs,
            journal,
            attachPhotos = { draft, job ->
                database.outbox().attach(draft.scope.ownerKey, draft.scope.memberId, draft.photoTarget, job)
            },
            wakeOutbox = outbox::wake,
        )
    }

    /**
     * Recovers interrupted operations, then restores a remembered session. Runs once per process in the services' scope;
     * a failed start runs again on the next call, and a cancelled caller never stops it.
     */
    suspend fun start() = withContext(Dispatchers.IO) { startup.start() }

    /** PDF copies never outlive the process that downloaded them. */
    private fun clearPdfs() {
        try {
            pdfs.clear()
        } catch (_: StorageFailure) {
            // Sign-out and the next workspace change clear the folder again.
        }
    }

    private companion object {
        const val JOURNAL_KEY = "garage-journal-v1"
    }
}
