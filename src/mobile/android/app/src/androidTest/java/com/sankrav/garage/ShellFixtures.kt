package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.auth.Account
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.features.alerts.AlertTaps
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.auth.InvitationLinks
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.notes.NotesModel
import com.sankrav.garage.features.photos.PhotosModel
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.work.WorkModel
import com.sankrav.garage.features.workshop.WorkshopModel

/** Real feature models over the app's services. Screens under test render without calling the network. */
internal fun testFeatures(): FeatureModels {
    val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as GarageApplication
    val services = app.services
    return FeatureModels(
        auth = AuthModel(services.auth, InvitationLinks("garage.example.in", ""), SavedStateHandle()),
        workshop = WorkshopModel(services.workshops, services.session, SavedStateHandle()),
        jobs = JobsModel(services.jobs, services.customers),
        tabs =
            JobFeatures(
                PhotosModel(services, SavedStateHandle()),
                NotesModel(services.outbox),
                WorkModel(services.api, services.session, services.journal),
                DocumentsModel(services.api, services.session, services.journal, services.pdfs),
                services.outbox,
            ) { services.photos.images },
        intake = IntakeModel(services.customers, services.drafts, services.intake),
        shell =
            ShellFeatures(
                AlertsModel(services.alerts, services.session, services.push.ready),
                StaffModel(services.api, services.session),
                services.push,
                AlertTaps(SavedStateHandle()),
            ),
    )
}

internal val testWorkshops =
    listOf(
        WorkshopSummary("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "Shree Ganesh Motors", WorkshopRole.Adviser, "member-a"),
        WorkshopSummary("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "Ganesh Motors Annexe", WorkshopRole.Owner, "member-b"),
    )

internal val testAccount = Account(StaffUser("user-1", "Asha Patil", "asha@example.test", emailVerified = true), testWorkshops)

internal fun testWorkspace(epoch: Long = 1) = Workspace(testAccount, testWorkshops.first(), epoch)
