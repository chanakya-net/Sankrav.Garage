package com.sankrav.garage

import android.Manifest
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.photos.ForegroundLocation
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.photos.GalleryPicker
import com.sankrav.garage.features.photos.PhotosModel
import com.sankrav.garage.features.photos.PickerTicket
import com.sankrav.garage.features.photos.Prompt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal class PhotoLifecycleTest {
    private val ws = testWorkspace()
    private val job = garageJson.decodeFromString<JobDetailDto>(shownDetail("InProgress", ""))
    private val result = listOf("content://media/picker/1".toUri())

    @Test
    fun completingJobDismissesCaptureAndRemovalButKeepsViewer() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            val model = testFeatures().tabs.photos
            model.bind(ws, job.id)
            val active = requireNotNull(model.task)
            active.viewing = "saved"
            active.removalId = "saved"
            assertTrue(active.capture.beginPicker())
            assertFalse(active.capture.beginPicker())
            active.capture.start(true)
            assertFalse(active.capture.camera)
            model.observeJob(job.copy(workStatus = JobWorkStatus.WorkComplete))
            val locked = requireNotNull(model.task)
            assertEquals("saved", locked.viewing)
            assertNull(locked.removalId)
            assertFalse(locked.canRemove)
            assertFalse(locked.capture.beginPicker())
            locked.capture.start(true)
            assertFalse(locked.capture.camera)
            active.capture.picked(result)
            assertFalse(active.capture.choosing)
            locked.details = true
            locked.closeViewer()
            assertFalse(locked.details)
            assertNull(locked.viewing)
            for (status in listOf(JobWorkStatus.Delivered, JobWorkStatus.Cancelled, JobWorkStatus.WorkComplete)) {
                model.observeJob(job.copy(workStatus = status))
                val readOnly = requireNotNull(model.task)
                assertFalse(readOnly.canRemove)
                assertFalse(readOnly.capture.beginPicker())
                readOnly.capture.start(false)
                assertFalse(readOnly.capture.camera)
            }
            model.observeJob(job.copy(workStatus = JobWorkStatus.InProgress))
            val opened = requireNotNull(model.task)
            assertTrue(opened.canRemove)
            assertTrue(opened.capture.beginPicker())
            opened.capture.picked(emptyList())
            model.reset()
        }
    }

    @Test
    fun pickerRetainsOnlyRemainingGuidePrompts() {
        val model = testFeatures().tabs.photos
        model.bind(ws, job.id)
        val task = requireNotNull(model.task)
        task.capture.start(true, listOf(Prompt.Inside))
        val encoded = PickerTicket.forTask(task).encode()
        val restored = requireNotNull(PickerTicket.decode(encoded))
        assertEquals(listOf(Prompt.Inside), restored.guide)
        assertEquals(Prompt.Inside, restored.prompt)
        assertEquals(Prompt.entries, PickerTicket.decode(encoded.substringBeforeLast('|'))?.guide)
        model.reset()
    }

    @Test
    fun pickerRestoresOnlyItsOriginalMemberAndJobAndConsumesOnce() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            val model = testFeatures().tabs.photos
            model.bind(ws, job.id)
            val task = requireNotNull(model.task)
            val state = SavedStateHandle()
            val live = GalleryPicker(state) { SessionState.Active(ws) }
            live.open(task)
            val ticket = requireNotNull(live.ticket)
            assertTrue(live.shouldLaunch(ticket))
            assertFalse(live.shouldLaunch(ticket))
            assertEquals(ticket, PickerTicket.decode(ticket.encode()))
            assertFalse(ticket.matches(ws.copy(workshop = ws.workshop.copy(memberId = "replacement"))))
            assertFalse(ticket.matches(ws.copy(workshop = ws.workshop.copy(role = WorkshopRole.Mechanic))))
            assertFalse(ticket.matches(ws.copy(workshop = ws.workshop.copy(workshopId = "other"))))
            var session: SessionState = SessionState.Restoring
            val replay = GalleryPicker(state) { session }
            assertFalse(replay.shouldLaunch(ticket))
            replay.received(ticket, result)
            assertTrue(state.keys().isEmpty())
            assertNull(replay.claim(ws))
            session = SessionState.Active(ws)
            assertEquals(job.id, replay.claim(ws))
            assertNull(replay.claim(ws))
            model.reset()
            model.bind(ws, job.id)
            val restored = requireNotNull(model.task)
            replay.applyTo(restored)
            assertTrue(restored.capture.choosing)
            restored.capture.discard()
            replay.applyTo(restored)
            assertFalse(restored.capture.choosing)
            model.reset()
        }
    }

    @Test
    fun wrongJobAndSignOutRejectReplayedImages() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            val model = testFeatures().tabs.photos
            model.bind(ws, job.id)
            val original = requireNotNull(model.task)
            val state = SavedStateHandle()
            val live = GalleryPicker(state) { SessionState.Active(ws) }
            live.open(original)
            val ticket = requireNotNull(live.ticket)
            val signedOut = GalleryPicker(state) { SessionState.SignedOut() }
            val replay = GalleryPicker(state) { SessionState.Active(ws) }
            signedOut.received(ticket, result)
            assertNull(signedOut.claim(ws))
            replay.received(ticket, result)
            assertEquals(job.id, replay.claim(ws))
            model.bind(ws, "different-job")
            val different = requireNotNull(model.task)
            replay.applyTo(different)
            assertFalse(different.capture.choosing)
            model.reset()
        }
    }

    @Test
    fun closingWithoutAPhotosTaskDropsAClaimedResultButKeepsAnUnclaimedColdStart() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            val model = testFeatures().tabs.photos
            model.bind(ws, job.id)
            val state = SavedStateHandle()
            val live = GalleryPicker(state) { SessionState.Active(ws) }
            live.open(requireNotNull(model.task))
            val ticket = requireNotNull(live.ticket)
            model.reset()
            var session: SessionState = SessionState.Restoring
            val cold = GalleryPicker(state) { session }
            assertTrue(cold.restoring)
            cold.received(ticket, result)
            assertTrue(cold.restoring)
            session = SessionState.Active(ws)
            assertEquals(job.id, cold.claim(ws))
            // Once claimed, closing the job or losing access before the Photos tab binds must drop it.
            assertFalse(cold.restoring)
        }
    }

    @Test
    fun coldStartPickerResultReachesThePhotosTaskOfTheJobItOpens() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            var session: SessionState = SessionState.Restoring
            val (photos, ticket) = coldStart { session }
            val jobs = JobsModel(services().jobs, services().customers, photos::reset)
            photos.picker.received(ticket, result)
            session = SessionState.Active(ws)
            // The shell resets every feature when the restored session's epoch arrives.
            photos.reset()
            assertEquals(job.id, photos.pendingPickerJob)
            // Selecting the job resets the feature tabs. The claimed result must survive until the task applies it.
            assertEquals(job.id, photos.restorePickerJob(ws, jobs::select))
            assertEquals(job.id, jobs.state.value.selectedId)
            photos.bind(ws, job.id)
            assertTrue(requireNotNull(photos.task).capture.choosing)
            photos.reset()
            jobs.reset()
        }
    }

    @Test
    fun aClaimedResultIsDroppedWhenItsJobClosesOrAnotherBinds() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            val session: SessionState = SessionState.Active(ws)
            val (closed, first) = coldStart { session }
            closed.picker.received(first, result)
            assertEquals(job.id, closed.restorePickerJob(ws) { })
            // Closing the job or losing access resets the tabs before the Photos task binds.
            closed.reset()
            closed.bind(ws, job.id)
            assertFalse(requireNotNull(closed.task).capture.choosing)
            closed.reset()
            val (other, second) = coldStart { session }
            other.picker.received(second, result)
            assertEquals(job.id, other.restorePickerJob(ws) { })
            other.bind(ws, "different-job")
            assertFalse(other.picker.claimed(job.id))
            other.bind(ws, job.id)
            assertFalse(requireNotNull(other.task).capture.choosing)
            other.reset()
        }
    }

    @Test
    fun signOutDropsColdStartPickerStateSynchronously() {
        InstrumentationRegistry.getInstrumentation().runOnMainSync {
            var session: SessionState = SessionState.Restoring
            val (returned, ticket) = coldStart { session }
            returned.picker.received(ticket, result)
            assertEquals(job.id, returned.pendingPickerJob)
            val (open, _) = coldStart { session }
            assertTrue(open.picker.restoring)
            session = SessionState.SignedOut()
            returned.reset()
            open.reset()
            assertNull(returned.pendingPickerJob)
            assertFalse(returned.picker.restoring)
            assertNull(open.picker.ticket)
            assertFalse(open.picker.restoring)
        }
    }

    /** A ticket saved by a process that died with the picker open, restored into a fresh Photos model. */
    private fun coldStart(session: () -> SessionState): Pair<PhotosModel, PickerTicket> {
        val origin = testFeatures().tabs.photos
        origin.bind(ws, job.id)
        val state = SavedStateHandle()
        val live = GalleryPicker(state) { SessionState.Active(ws) }
        live.open(requireNotNull(origin.task))
        val ticket = requireNotNull(live.ticket)
        origin.reset()
        val restored = PhotosModel(services(), state, session)
        assertEquals(ticket, restored.picker.ticket)
        return restored to ticket
    }

    private fun services(): GarageServices {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext
        return (app as GarageApplication).services
    }

    @Test
    fun captureDoesNotWaitForAFixWhenLocationServicesAreOff() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        instrumentation.uiAutomation.grantRuntimePermission(context.packageName, Manifest.permission.ACCESS_COARSE_LOCATION)
        val scope = CoroutineScope(Dispatchers.Unconfined)
        try {
            assertNull(ForegroundLocation(context) { false }.capture(scope))
            assertNotNull(ForegroundLocation(context) { true }.capture(scope))
        } finally {
            scope.cancel()
        }
    }
}
