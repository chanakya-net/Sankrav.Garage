package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.favourites.FavouriteModel
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.features.work.WorkHost
import com.sankrav.garage.features.work.WorkModel
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

internal class FavouriteModelTest {
    private fun client(h: JobsHarness) = GarageApi(h.server.url("/api/").toString(), "test")

    @Test
    fun workshopEditorIsIndependentOfJobRevisionAndJobAccessToWrites() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/work" -> json(200, workJson(reads.incrementAndGet() + 1).replace("InProgress", "Delivered"))
                "GET /api/favourites" -> json(200, "[]")
                "POST /api/favourites" -> json(201, PART)
                "PUT /api/favourites/part" -> json(200, PART.replace("Filter", "Oil filter"))
                "DELETE /api/favourites/part" -> empty(204)
                else -> null
            }
        }.use { h ->
            val journal = OperationJournal(FakeOperationDao(), FakeDraftDao(), XorCipher(), FakeTransactor())
            val work = WorkModel(client(h), h.session, journal)
            val fav = work.favourites
            h.act { work.bind(h.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(2)), WorkHost({}, {}, {})) }
            h.waitFor { !work.state.busy }
            assertFalse(checkNotNull(work.state.rules).open)
            h.act { fav.open() }
            h.waitFor { !fav.state.busy }
            val draft = ItemDraft(description = "Filter", price = "1", unit = "pc")
            h.act {
                fav.edit(draft)
                work.reload()
            }
            h.waitFor { !work.state.busy }
            assertFalse(work.state.review)
            assertEquals(draft, fav.state.editing)
            h.act { fav.save() }
            h.waitFor { !fav.state.busy }
            assertEquals("Filter", fav.items.single().description)
            val sent = checkNotNull(h.requests("/api/favourites").last().body).utf8()
            assertFalse(sent.contains("expectedRevision"))
            h.act {
                fav.edit(ItemDraft.favourite(fav.items.single(), true).copy(description = "Oil filter"))
                fav.save()
            }
            h.waitFor { !fav.state.busy }
            assertEquals("Oil filter", fav.items.single().description)
            h.act {
                fav.confirmRemoval(fav.items.single())
                fav.remove()
            }
            h.waitFor { !fav.state.busy }
            assertEquals(R.string.work_favourite_removed, fav.state.notice)
            assertTrue(fav.items.isEmpty())
            assertEquals(2, reads.get())
            h.act { work.reset() }
            assertFalse(fav.state.visible)
        }
    }

    @Test
    fun failedPickerReadDoesNotMakeWorkStale() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/work" -> json(200, workJson())
                "GET /api/favourites" -> json(503, """{"code":"RateLimit.Unavailable"}""")
                else -> null
            }
        }.use { h ->
            val journal = OperationJournal(FakeOperationDao(), FakeDraftDao(), XorCipher(), FakeTransactor())
            val work = WorkModel(client(h), h.session, journal)
            h.act {
                work.bind(h.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(2)), WorkHost({}, {}, {}))
                work.favourites.reload()
            }
            h.waitFor { !work.state.busy && !work.favourites.state.busy }
            assertTrue(work.state.writeable)
            assertNull(work.state.error)
            assertEquals(R.string.error_rate_limit_unavailable, work.favourites.state.error)
            h.act { work.reset() }
        }
    }

    @Test
    fun mechanicCanReadButCannotOpenOrSubmitWorkshopEditor() {
        JobsHarness(role = "Mechanic") { json(200, "[${PART.replace("100", "null")}]") }.use { h ->
            val fav = FavouriteModel(client(h), h.session, h.model.viewModelScope)
            h.act {
                fav.bind(h.workspace)
                fav.reload()
            }
            h.waitFor { !fav.state.busy }
            assertNull(fav.items.single().unitPricePaise)
            h.act {
                fav.open()
                fav.edit(ItemDraft(description = "Filter", price = "10", unit = "pc"))
                fav.save()
                fav.confirmRemoval(fav.items.single())
                fav.remove()
            }
            assertFalse(fav.state.visible)
            assertEquals(1, h.routes.requests.size)
        }
    }

    @Test
    fun uncertainSaveChecksTheWorkshopListAndNeverRepeatsThePost() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, if (reads.incrementAndGet() == 1) "[]" else "[$PART]")
                "POST /api/favourites" -> json(502, "{}")
                else -> null
            }
        }.use { h ->
            val fav = FavouriteModel(client(h), h.session, h.model.viewModelScope)
            h.act {
                fav.bind(h.workspace)
                fav.open()
            }
            h.waitFor { !fav.state.busy }
            h.act {
                fav.edit(ItemDraft(description = "Filter", price = "1", unit = "pc"))
                fav.save()
            }
            h.waitFor { !fav.state.busy }
            assertEquals(R.string.intake_unconfirmed_save, fav.state.error)
            assertEquals("Filter", fav.items.single().description)
            assertNull(fav.state.editing)
            assertEquals(2, reads.get())
            assertEquals(3, h.requests("/api/favourites").size)
        }
    }

    @Test
    fun initialRateLimitStillOffersRetryAfterDismissAndReopen() {
        val reads = AtomicInteger()
        JobsHarness {
            if (reads.incrementAndGet() == 1) limited(429) else json(200, "[$PART]")
        }.use { h ->
            val fav = FavouriteModel(client(h), h.session, h.model.viewModelScope)
            h.act {
                fav.bind(h.workspace)
                fav.open()
            }
            h.waitFor { !fav.state.busy }
            h.act {
                fav.dismiss()
                fav.open()
            }
            assertTrue(fav.state.listUnavailable)
            assertTrue(fav.state.showRetry)
            assertEquals(R.string.error_rate_limit_exceeded, fav.state.error)
            assertEquals(1, reads.get())
            h.waitFor { !coolingDown(fav.state.retryAt) }
            h.act { fav.reload() }
            h.waitFor { !fav.state.busy }
            assertFalse(fav.state.listUnavailable)
            assertFalse(fav.state.showRetry)
            assertEquals("Filter", fav.items.single().description)
        }
    }

    @Test
    fun uncertainFavouriteWithCooldownCannotBeReplayedOrMistakenForAnEmptyList() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, if (reads.incrementAndGet() == 1) "[]" else "[$PART]")
                "POST /api/favourites" -> limited(502)
                else -> null
            }
        }.use { h ->
            val fav = FavouriteModel(client(h), h.session, h.model.viewModelScope)
            h.act {
                fav.bind(h.workspace)
                fav.open()
            }
            h.waitFor { !fav.state.busy }
            val item = ItemDraft(description = "Filter", unit = "pc", price = "1")
            h.act {
                fav.edit(item)
                fav.save()
            }
            h.waitFor { !fav.state.busy }
            h.act {
                fav.dismiss()
                fav.open()
                fav.edit(item)
                fav.save()
            }
            assertTrue(fav.state.needsRefresh)
            assertTrue(fav.state.showRetry)
            assertNull(fav.state.editing)
            h.waitFor { !coolingDown(fav.state.retryAt) }
            h.act { fav.reload() }
            h.waitFor { !fav.state.busy }
            assertFalse(fav.state.listUnavailable)
            assertEquals(1, h.routes.count("POST /api/favourites"))
            assertEquals("Filter", fav.items.single().description)
        }
    }

    private fun limited(status: Int) =
        MockResponse
            .Builder()
            .code(status)
            .addHeader("Retry-After", "1")
            .body(if (status == 429) """{"code":"RateLimit.Exceeded"}""" else "{}")
            .build()

    private companion object {
        const val PART = """{"id":"part","kind":"Part","description":"Filter","unit":"pc","unitPricePaise":100}"""
    }
}
