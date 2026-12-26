package com.sankrav.garage

import android.content.ActivityNotFoundException
import android.content.Intent
import android.os.Bundle
import android.os.StrictMode
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.ReportDrawnWhen
import androidx.activity.compose.setContent
import androidx.activity.viewModels
import androidx.browser.customtabs.CustomTabsIntent
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.withFrameNanos
import androidx.core.net.toUri
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.createSavedStateHandle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.CreationExtras
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.sankrav.garage.core.net.Connectivity
import com.sankrav.garage.core.notifications.AlertNotifier
import com.sankrav.garage.features.alerts.AlertTaps
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.notes.NotesModel
import com.sankrav.garage.features.photos.PhotoPickerHost
import com.sankrav.garage.features.photos.PhotosModel
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.work.WorkModel
import com.sankrav.garage.features.workshop.WorkshopModel
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.AppearanceStore
import com.sankrav.garage.theme.Brightness
import kotlinx.coroutines.launch

/**
 * The single activity (singleTask). Edge to edge and FLAG_SECURE on every variant except an explicitly opted-in local
 * developmentDebug build. Never keep a return code in the task intent or saved state.
 */
internal class MainActivity : ComponentActivity() {
    private val services: GarageServices
        get() = (application as GarageApplication).services

    private val auth: AuthModel by viewModels {
        factory { AuthModel(services.auth) }
    }
    private var tabOpen = false
    private val workshop: WorkshopModel by viewModels {
        factory { WorkshopModel(services.workshops, services.session, createSavedStateHandle(), verifyOwner = auth::verifyOwner) }
    }
    private val notes: NotesModel by viewModels { factory { NotesModel(services.outbox) } }
    private val photos: PhotosModel by viewModels { factory { PhotosModel(services, createSavedStateHandle()) } }
    private val work: WorkModel by viewModels { factory { WorkModel(services.api, services.session, services.journal) } }
    private val documents: DocumentsModel by viewModels {
        factory { DocumentsModel(services.api, services.session, services.journal, services.pdfs) }
    }
    private val alerts: AlertsModel by viewModels {
        factory { AlertsModel(services.alerts, services.session, services.push.ready) }
    }
    private val staff: StaffModel by viewModels { factory { StaffModel(services.api, services.session) } }
    private val taps: AlertTaps by viewModels { factory { AlertTaps(createSavedStateHandle()) } }
    private val shell by lazy { ShellFeatures(alerts, staff, services.push, taps) }
    private val tabs by lazy { JobFeatures(photos, notes, work, documents, services.outbox) { services.photos.images } }
    private val jobs: JobsModel by viewModels {
        factory { JobsModel(services.jobs, services.customers, tabs::reset, notes::block, work::reload) }
    }
    private val intake: IntakeModel by viewModels {
        factory { IntakeModel(services.customers, services.drafts, services.intake, cleanup = services.outbox::clearDrafts) }
    }
    private val garage: GarageModel by viewModels {
        factory {
            val app = services
            val store = AppearanceStore(applicationContext)
            val hooks = FeatureHooks(auth, workshop, jobs, intake, documents, shell)
            GarageModel(app.session, StoredAppearance(store), hooks, app::start, Connectivity(applicationContext).online)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (BuildConfig.DEBUG) {
            val policy =
                StrictMode.ThreadPolicy
                    .Builder(StrictMode.getThreadPolicy())
                    .detectDiskReads()
                    .detectDiskWrites()
                    .detectNetwork()
                    .penaltyLog()
                    .build()
            StrictMode.setThreadPolicy(policy)
        }
        applyGarageWindow()
        if (!BuildConfig.ALLOW_SCREENSHOTS) window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        tabOpen = savedInstanceState?.getBoolean(TAB_OPEN) == true
        handleReturn(intent)
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                auth.browser.collect(::openTab)
            }
        }
        // After recreation the saved tap (if not yet taken) is already in AlertTaps; the old intent is not read again.
        if (savedInstanceState == null) taps.offer(AlertNotifier.tapOf(intent))
        setContent { Root() }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleReturn(intent)
        taps.offer(AlertNotifier.tapOf(intent))
    }

    override fun onResume() {
        super.onResume()
        if (tabOpen && !isInMultiWindowMode && !isChangingConfigurations) {
            tabOpen = false
            auth.cancel()
        }
        // Coming back from a PDF viewer or the print service ends every read grant handed out (SPEC 4.6).
        services.pdfs.revokeAll()
    }

    @Composable
    private fun Root() {
        val model = garage
        val state by model.state.collectAsStateWithLifecycle()
        val features = remember { FeatureModels(auth, workshop, jobs, intake, tabs, shell) }
        val light =
            when (state.appearance?.mode) {
                Brightness.Dark -> false
                Brightness.Light -> true
                else -> !isSystemInDarkTheme()
            }
        SideEffect {
            val bars = WindowCompat.getInsetsController(window, window.decorView)
            bars.isAppearanceLightStatusBars = light
            bars.isAppearanceLightNavigationBars = light
        }
        PhotoPickerHost(photos, state.session)
        GarageScreen(state, model::dispatch, features)
        ReportDrawnWhen { state.ready && !state.retrying }
        LaunchedEffect(model) {
            withFrameNanos { }
            model.start()
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        outState.putBoolean(TAB_OPEN, tabOpen)
        super.onSaveInstanceState(outState)
    }

    private fun openTab(url: String) {
        try {
            tabOpen = true
            CustomTabsIntent.Builder().build().launchUrl(this, url.toUri())
            auth.tabOpened()
        } catch (_: ActivityNotFoundException) {
            tabOpen = false
            auth.cancel(failed = true)
        }
    }

    private fun handleReturn(incoming: Intent) {
        if (incoming.action != Intent.ACTION_VIEW) return
        tabOpen = false
        val link = incoming.dataString
        incoming.data = null
        if (incoming.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0) auth.receive(link)
    }

    private companion object {
        const val TAB_OPEN = "account-tab-open"
    }
}

private inline fun <reified T : ViewModel> factory(crossinline create: CreationExtras.() -> T) =
    viewModelFactory {
        initializer { create() }
    }

/** Holds the feature models, never the activity, so the root model cannot leak a destroyed activity. */
private class FeatureHooks(
    private val auth: AuthModel,
    private val workshop: WorkshopModel,
    private val jobs: JobsModel,
    private val intake: IntakeModel,
    private val documents: DocumentsModel,
    private val shell: ShellFeatures,
) : ShellHooks {
    override fun resetWorkspace(signedOut: Boolean) {
        auth.reset(signedOut)
        workshop.reset(signedOut)
        jobs.reset()
        intake.reset()
        shell.reset()
    }

    override fun openJob(jobId: String) = openCreatedJob(jobs, documents, jobId)
}

/**
 * Opens a newly confirmed intake job on Documents and arms the automatic first receipt.
 * Order matters: [JobsModel.openJob] resets the previous job's tab models, including [DocumentsModel], so
 * [DocumentsModel.expectIntake] must run after it.
 */
internal fun openCreatedJob(
    jobs: JobsModel,
    documents: DocumentsModel,
    jobId: String,
) {
    jobs.openJob(jobId)
    documents.expectIntake(jobId)
    jobs.selectTab(JobTab.Documents)
}

private class StoredAppearance(
    private val store: AppearanceStore,
) : AppearancePort {
    override suspend fun load(): Appearance = store.load()

    override suspend fun save(appearance: Appearance) = store.save(appearance)
}
