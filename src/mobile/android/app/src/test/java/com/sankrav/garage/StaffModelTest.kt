package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.staff.StaffSection
import com.sankrav.garage.features.staff.days
import kotlinx.coroutines.cancel
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

internal class StaffModelTest {
    private val profile =
        """
        {"id":"$WORKSHOP_A","name":"Garage A","phone":"9876543210","address":"Pune","timeZone":"Asia/Kolkata",
        "documentLanguage":"mr-IN","createdAt":"2026-01-01T00:00:00Z","jobAgeingDays":7}
        """.trimIndent()

    private val ownerRow =
        """
        {"memberId":"$MEMBER_A","staffUserId":"$USER","displayName":"Asha","role":"Owner","status":"Active",
        "createdAt":"2026-01-01T00:00:00Z"}
        """.trimIndent()

    private fun owner(handler: (RecordedRequest) -> MockResponse?) =
        JobsHarness(role = "Owner") { request ->
            handler(request) ?: when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A" -> json(200, profile)
                "GET /api/workshops/$WORKSHOP_A/members" -> json(200, "[$ownerRow]")
                "GET /api/workshops/$WORKSHOP_A/invitations" -> json(200, "[]")
                "GET /api/workshop/document-settings" -> json(200, DOCUMENT_SETTINGS)
                "GET /api/workshop/work-settings" -> json(200, WORK_SETTINGS)
                "GET /api/favourites" -> json(200, "[]")
                else -> null
            }
        }

    private fun JobsHarness.staff(): StaffModel {
        val model = StaffModel(GarageApi(server.url("/api/").toString(), "test"), session)
        act { model.bind(workspace) }
        waitFor { !model.state.busy && model.state.profile != null }
        return model
    }

    private fun JobsHarness.done(model: StaffModel) =
        act {
            model.reset()
            model.viewModelScope.cancel()
        }

    @Test
    fun ageingSaveSendsTheWholeProfileWithOnlyTheThresholdChanged() {
        val saved = profile.replace("\"jobAgeingDays\":7", "\"jobAgeingDays\":12")
        owner { request -> if (route(request) == "PATCH /api/workshops/$WORKSHOP_A") json(200, saved) else null }.use { h ->
            val model = h.staff()
            assertEquals("7", model.state.forms.ageing)
            h.act {
                model.edit(model.state.forms.copy(ageing = " 12 "))
                model.saveAgeing()
            }
            h.waitFor { !model.state.busy && model.state.profile?.jobAgeingDays == 12 }
            val sent = checkNotNull(h.requests("/api/workshops/$WORKSHOP_A").single { it.method == "PATCH" }.body).utf8()
            val expected =
                """{"name":"Garage A","phone":"9876543210","address":"Pune","timeZone":"Asia/Kolkata",""" +
                    """"documentLanguage":"mr-IN","jobAgeingDays":12}"""
            assertEquals(expected, sent)
            assertEquals(R.string.staff_ageing_saved, model.state.notice)
            h.done(model)
        }
    }

    @Test
    fun outOfRangeSettingsAreNeverSent() {
        owner { null }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(ageing = "0", linkDays = "61", approvalDays = "15"))
                model.saveAgeing()
                model.saveDocuments()
                model.saveWork()
            }
            Thread.sleep(SETTLE_MS)
            assertTrue(h.routes.requests.none { it.method != "GET" })
            h.done(model)
        }
    }

    @Test
    fun nonOwnersNeverLoadStaffSettings() {
        JobsHarness(role = "Adviser") { null }.use { h ->
            val model = StaffModel(GarageApi(h.server.url("/api/").toString(), "test"), h.session)
            h.act { model.bind(h.workspace) }
            Thread.sleep(SETTLE_MS)
            assertNull(model.state.epoch)
            assertTrue(h.requests("/api/workshops/$WORKSHOP_A/members").isEmpty())
            h.done(model)
        }
    }

    private val mechanicRow =
        """
        {"memberId":"$MEMBER_B","staffUserId":"$OTHER_USER","displayName":"Aarav","role":"Mechanic","status":"Active",
        "createdAt":"2026-01-01T00:00:00Z"}
        """.trimIndent()

    @Test
    fun ageingSaveReadsTheLatestProfileSoAnotherEditSurvives() {
        val reads = AtomicInteger()
        val renamed = profile.replace("Garage A", "Garage A Motors")
        owner { request ->
            when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A" -> json(200, if (reads.incrementAndGet() == 1) profile else renamed)
                "PATCH /api/workshops/$WORKSHOP_A" -> json(200, renamed.replace("\"jobAgeingDays\":7", "\"jobAgeingDays\":9"))
                else -> null
            }
        }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(ageing = "9"))
                model.saveAgeing()
            }
            h.waitFor { !model.state.busy && model.state.profile?.jobAgeingDays == 9 }
            val sent = checkNotNull(h.requests("/api/workshops/$WORKSHOP_A").single { it.method == "PATCH" }.body).utf8()
            assertTrue(sent, sent.contains("\"name\":\"Garage A Motors\""))
            assertEquals(2, reads.get())
            h.done(model)
        }
    }

    @Test
    fun rejectedRoleChangeReReadsTheTeamAndKeepsTheRejection() {
        val lists = AtomicInteger()
        val removed = mechanicRow.replace("\"Active\"", "\"Removed\"")
        owner { request ->
            when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A/members" -> {
                    json(200, if (lists.incrementAndGet() == 1) "[$ownerRow,$mechanicRow]" else "[$ownerRow,$removed]")
                }

                "PATCH /api/workshops/$WORKSHOP_A/members/$MEMBER_B" -> {
                    json(409, """{"code":"Member.AlreadyRemoved"}""")
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val model = h.staff()
            val mechanic = model.state.active.single { it.memberId == MEMBER_B }
            h.act { model.changeRole(mechanic, WorkshopRole.Adviser) }
            h.waitFor { !model.state.busy && model.state.error != null }
            assertEquals(2, lists.get())
            assertTrue(model.state.active.none { it.memberId == MEMBER_B })
            assertEquals(1, model.state.removed.size)
            h.done(model)
        }
    }

    @Test
    fun roleChangeKeepsTheTeamSortedByRole() {
        val promoted = mechanicRow.replace("\"Mechanic\"", "\"Owner\"")
        owner { request ->
            when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A/members" -> json(200, "[$mechanicRow,$ownerRow]")
                "PATCH /api/workshops/$WORKSHOP_A/members/$MEMBER_B" -> json(200, promoted)
                else -> null
            }
        }.use { h ->
            val model = h.staff()
            assertEquals(listOf("Asha", "Aarav"), model.state.members?.map { it.displayName })
            h.act { model.changeRole(model.state.active.single { it.memberId == MEMBER_B }, WorkshopRole.Owner) }
            h.waitFor { !model.state.busy && model.state.notice != null }
            assertEquals(listOf("Aarav", "Asha"), model.state.members?.map { it.displayName })
            h.done(model)
        }
    }

    @Test
    fun forbiddenSaveDropsTheOwnerScreen() {
        owner { request -> if (route(request) == "PUT /api/workshop/work-settings") json(403, """{"code":"Auth.Forbidden"}""") else null }
            .use { h ->
                val model = h.staff()
                h.act {
                    model.edit(model.state.forms.copy(approvalDays = "5"))
                    model.saveWork()
                }
                h.waitFor { model.state.epoch == null }
                assertNull(model.state.members)
                h.done(model)
            }
    }

    @Test
    fun forbiddenFavouritesReadAlsoDropsTheOwnerScreen() {
        owner { request -> if (route(request) == "GET /api/favourites") json(403, """{"code":"Auth.Forbidden"}""") else null }.use { h ->
            val model = h.staff()
            h.act { model.select(StaffSection.Favourites) }
            h.waitFor { model.state.epoch == null }
            assertNull(model.state.members)
            assertFalse(model.favourites.state.visible)
            h.done(model)
        }
    }

    @Test
    fun retryAfterHoldsEveryWriteUntilItPasses() {
        owner { request ->
            if (route(request) == "PUT /api/workshop/work-settings") {
                MockResponse
                    .Builder()
                    .code(429)
                    .addHeader("Content-Type", "application/json")
                    .addHeader("Retry-After", "30")
                    .body("""{"code":"RateLimit.Exceeded"}""")
                    .build()
            } else {
                null
            }
        }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(approvalDays = "5", ageing = "9"))
                model.saveWork()
            }
            h.waitFor { !model.state.busy && model.state.retryAt != null }
            h.act {
                model.saveWork()
                model.saveAgeing()
                model.reload()
            }
            Thread.sleep(SETTLE_MS)
            assertFalse(model.state.busy)
            assertEquals(1, h.routes.requests.count { it.method != "GET" })
            assertNotNull(model.state.retryAt)
            h.done(model)
        }
    }

    @Test
    fun uncertainInviteStaysFlaggedWhenTheListCannotBeRead() {
        val lists = AtomicInteger()
        owner { request ->
            when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A/invitations" -> if (lists.incrementAndGet() == 1) json(200, "[]") else json(500, "{}")
                "POST /api/workshops/$WORKSHOP_A/invitations" -> json(502, "{}")
                else -> null
            }
        }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(inviteEmail = "ravi@example.test"))
                model.invite()
            }
            h.waitFor { !model.state.busy && model.state.error != null }
            assertTrue(model.state.inviteUnconfirmed)
            assertEquals(2, lists.get())
            h.done(model)
        }
    }

    @Test
    fun choosingASectionClearsTheLastErrorAndBackReturnsToTheHub() {
        owner { request -> if (route(request) == "PUT /api/workshop/work-settings") json(422, "{}") else null }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(approvalDays = "5"))
                model.saveWork()
            }
            h.waitFor { !model.state.busy && model.state.error != null }
            h.act { model.select(StaffSection.Ageing) }
            assertNull(model.state.error)
            assertTrue(model.state.open)
            h.act { model.back() }
            assertFalse(model.state.open)
            h.done(model)
        }
    }

    private fun limited(
        status: Int,
        code: String,
    ): MockResponse =
        MockResponse
            .Builder()
            .code(status)
            .addHeader("Content-Type", "application/json")
            .addHeader("Retry-After", "30")
            .body("""{"code":"$code"}""")
            .build()

    private fun JobsHarness.inviteWith(reply: MockResponse): Pair<StaffModel, Int> {
        val model = staff()
        act {
            model.edit(model.state.forms.copy(inviteEmail = "ravi@example.test"))
            model.invite()
        }
        waitFor { !model.state.busy && model.state.retryAt != null }
        Thread.sleep(SETTLE_MS)
        return model to requests("/api/workshops/$WORKSHOP_A/invitations").count { it.method == "GET" }
    }

    @Test
    fun rateLimitedInviteIsARejectionNotAnUncertainSend() {
        val reply = limited(503, "RateLimit.Unavailable")
        owner { request -> if (route(request) == "POST /api/workshops/$WORKSHOP_A/invitations") reply else null }.use { h ->
            val (model, reads) = h.inviteWith(reply)
            assertFalse(model.state.inviteUnconfirmed)
            assertEquals(1, reads)
            assertEquals(R.string.error_rate_limit_unavailable, model.state.error)
            h.done(model)
        }
    }

    @Test
    fun identityOutageRejectsInviteWithoutAnUncertainWrite() {
        val reply = limited(503, "Identity.Unavailable")
        owner { request -> if (route(request) == "POST /api/workshops/$WORKSHOP_A/invitations") reply else null }.use { h ->
            val (model, reads) = h.inviteWith(reply)
            assertFalse(model.state.inviteUnconfirmed)
            assertEquals(1, reads)
            assertEquals(R.string.sso_unavailable, model.state.error)
            h.done(model)
        }
    }

    @Test
    fun uncertainInviteWaitsOutRetryAfterBeforeCheckingTheList() {
        val reply = limited(502, "Internal.Unexpected")
        owner { request -> if (route(request) == "POST /api/workshops/$WORKSHOP_A/invitations") reply else null }.use { h ->
            val (model, reads) = h.inviteWith(reply)
            assertTrue(model.state.inviteUnconfirmed)
            assertEquals(1, reads)
            h.done(model)
        }
    }

    @Test
    fun confirmedRemovalShowsEvenWhenTheReReadFails() {
        val lists = AtomicInteger()
        owner { request ->
            when (route(request)) {
                "GET /api/workshops/$WORKSHOP_A/members" -> {
                    if (lists.incrementAndGet() == 1) json(200, "[$ownerRow,$mechanicRow]") else json(500, "{}")
                }

                "DELETE /api/workshops/$WORKSHOP_A/members/$MEMBER_B" -> {
                    empty(204)
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val model = h.staff()
            h.act {
                model.askRemove(model.state.active.single { it.memberId == MEMBER_B })
                model.remove()
            }
            h.waitFor { !model.state.busy && lists.get() == 2 }
            assertTrue(model.state.active.none { it.memberId == MEMBER_B })
            assertEquals(R.string.staff_member_removed, model.state.notice)
            assertNull(model.state.error)
            h.done(model)
        }
    }

    @Test
    fun aNoticeIsClearedOnlyByTheOneThatShowedIt() {
        owner { request -> if (route(request) == "PUT /api/workshop/work-settings") json(200, WORK_SETTINGS.replace("3", "5")) else null }
            .use { h ->
                val model = h.staff()
                h.act {
                    model.edit(model.state.forms.copy(approvalDays = "5"))
                    model.saveWork()
                }
                h.waitFor { !model.state.busy && model.state.notice != null }
                h.act { model.noticeShown(R.string.staff_ageing_saved) }
                assertEquals(R.string.staff_work_settings_saved, model.state.notice)
                h.act { model.noticeShown(R.string.staff_work_settings_saved) }
                assertNull(model.state.notice)
                h.done(model)
            }
    }

    @Test
    fun pullToRefreshOnFavouritesReadsFavourites() {
        owner { null }.use { h ->
            val model = h.staff()
            h.act { model.select(StaffSection.Favourites) }
            h.waitFor { !model.favourites.state.busy && h.requests("/api/favourites").size == 1 }
            val members = h.requests("/api/workshops/$WORKSHOP_A/members").size
            h.act { model.refresh() }
            h.waitFor { !model.favourites.state.busy && h.requests("/api/favourites").size == 2 }
            assertEquals(members, h.requests("/api/workshops/$WORKSHOP_A/members").size)
            h.done(model)
        }
    }

    @Test
    fun staffRetryAfterAlsoHoldsFavouriteReads() {
        val limit = limited(429, "RateLimit.Exceeded")
        owner { request -> if (route(request) == "PUT /api/workshop/work-settings") limit else null }.use { h ->
            val model = h.staff()
            h.act {
                model.edit(model.state.forms.copy(approvalDays = "5"))
                model.saveWork()
            }
            h.waitFor { !model.state.busy && model.state.retryAt != null }
            h.act {
                model.select(StaffSection.Favourites)
                model.refresh()
            }
            Thread.sleep(SETTLE_MS)
            assertTrue(h.requests("/api/favourites").isEmpty())
            assertTrue(model.favourites.state.visible)
            assertTrue(model.favourites.state.showRetry)
            h.done(model)
        }
    }

    @Test
    fun numbersCompareWithoutLeadingZeros() {
        assertEquals("1000", days("1000"))
        assertEquals("3650", days("03650"))
        assertEquals("12", days("012"))
        assertEquals("", days("000"))
        assertEquals("365", days("0365"))
        owner { null }.use { h ->
            val model = h.staff()
            val forms = model.state.forms
            assertFalse(forms.copy(ageing = "007").ageingChanged(model.state.profile))
            assertTrue(forms.copy(ageing = "8").ageingChanged(model.state.profile))
            assertFalse(forms.copy(linkDays = "07").documentsChanged(model.state.documents))
            assertFalse(forms.copy(approvalDays = "03").workChanged(model.state.work))
            h.done(model)
        }
    }

    private companion object {
        const val SETTLE_MS = 150L
        const val MEMBER_B = "b0000000-0000-0000-0000-00000000000b"
        const val OTHER_USER = "22222222-2222-2222-2222-222222222222"
        const val DOCUMENT_SETTINGS = """{"linkDefaultDays":7,"deleteAfterDeliveryDefault":false,"deleteAfterDeliveryDays":3}"""
        const val WORK_SETTINGS = """{"approvalLinkDays":3,"hidePricesFromMechanics":false}"""
    }
}
