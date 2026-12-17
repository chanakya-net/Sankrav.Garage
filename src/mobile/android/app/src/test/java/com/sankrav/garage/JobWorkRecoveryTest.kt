package com.sankrav.garage

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.features.work.WorkHost
import com.sankrav.garage.features.work.WorkModel
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

internal class JobWorkRecoveryTest {
    private val path = "/api/jobs/$JOB_ID"
    private val operations = FakeOperationDao()
    private val observed = AtomicInteger()

    private fun start(harness: JobsHarness): WorkModel {
        val client = GarageApi(harness.server.url("/api/").toString(), "test")
        val journal = OperationJournal(operations, FakeDraftDao(), XorCipher(), FakeTransactor())
        val model = WorkModel(client, harness.session, journal)
        val host = WorkHost({}, { observed.set(it.revision) }, { observed.set(-1) })
        harness.act { model.bind(harness.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(2)), host) }
        harness.waitFor { !model.state.busy }
        assertNull(model.state.error)
        return model
    }

    @Test
    fun conflictReloadsDedicatedProjectionAndRequiresReviewBeforeReapplying() {
        val reads = AtomicInteger()
        val writes = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> {
                    json(200, "[]")
                }

                "GET $path/work" -> {
                    when (reads.incrementAndGet()) {
                        1 -> json(200, workJson())
                        2 -> json(503, "{}")
                        else -> json(200, workJson(4))
                    }
                }

                "POST $path/lines" -> {
                    if (writes.incrementAndGet() == 1) json(409, conflictJson(detailJson(3))) else json(200, workJson(4))
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            val model = start(harness)
            val draft = ItemEditor(item = ItemDraft(description = "Brake oil", unit = "l"))
            harness.act {
                model.edit(draft)
                model.save("en")
            }
            harness.waitFor { !model.state.busy }
            assertEquals(3, observed.get())
            assertTrue(model.state.stale)
            assertEquals(draft, model.state.draft)
            harness.act {
                model.reviewed(true)
                model.save("en")
                model.reload()
            }
            harness.waitFor { !model.state.busy }
            assertEquals(
                4,
                model.state.rules
                    ?.work
                    ?.revision,
            )
            assertTrue(model.state.review)
            harness.act { model.save("en") }
            assertEquals(1, writes.get())
            harness.act {
                model.reviewed(true)
                model.save("en")
            }
            harness.waitFor { !model.state.busy }
            assertEquals(2, writes.get())
            assertTrue(checkNotNull(harness.requests("$path/lines").last().body).utf8().contains(""""expectedRevision":4"""))
            assertNull(model.state.draft)
        }
    }

    @Test
    fun malformedCompletionSuccessFreezesBodyUntilExplicitRetryInOriginalMembership() {
        val writes = AtomicInteger()
        val nested =
            """
            {"document":{"id":"doc","kind":"Completion","version":1,"jobId":"$JOB_ID","language":"kn-IN"},
              "replayed":true,"work":${workJson(3)}}
            """.trimIndent()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, "[]")
                "GET $path/work" -> json(200, workJson(if (writes.get() == 0) 2 else 3))
                "POST $path/completion" -> if (writes.incrementAndGet() == 1) json(201, "{}") else json(200, nested)
                else -> null
            }
        }.use { harness ->
            val model = start(harness)
            harness.act {
                model.edit(FinishDraft(false, "42"))
                model.save("kn")
                model.save("te")
            }
            harness.waitFor { !model.state.busy }
            val saved = model.state.pending.single()
            harness.act { model.reset() }
            val restored = start(harness)
            assertEquals(1, writes.get())
            assertFalse(restored.state.writeable)
            assertEquals(
                saved.id,
                restored.state.pending
                    .single()
                    .id,
            )
            harness.act { restored.retry(saved.id) }
            harness.waitFor { !restored.state.busy }
            val sent = harness.requests("$path/completion").map { checkNotNull(it.body).utf8() }
            assertEquals(listOf(saved.body, saved.body), sent)
            assertTrue(saved.body.contains(""""expectedRevision":2"""))
            assertTrue(saved.body.contains(""""language":"kn-IN""""))
            assertTrue(restored.state.pending.isEmpty())
            assertTrue(restored.state.writeable)
        }
    }

    @Test
    fun waitingForAnEstimateStillChecksActualChargesAndReportsBlockingLinesUntilReloaded() {
        val line = "d0000000-0000-0000-0000-00000000000d"
        val newer = AtomicBoolean()
        val waiting =
            workJson()
                .replace(
                    """"line"""",
                    """"$line"""",
                ).replace(""""approvalState":"None"""", """"approvalState":"WaitingForApproval"""")
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, "[]")
                "GET $path/work" -> json(200, if (newer.get()) waiting.replace(""""revision":2""", """"revision":3""") else waiting)
                "POST $path/completion" -> json(409, """{"code":"Completion.LinesNeedApproval","lineIds":["$line"]}""")
                else -> null
            }
        }.use { harness ->
            val model = start(harness)
            val complete = {
                harness.act {
                    model.edit(FinishDraft(false, ""))
                    model.save("en")
                }
                harness.waitFor { !model.state.busy }
            }
            complete()
            assertEquals(1, harness.requests("$path/completion").size)
            assertEquals(setOf(line), model.state.blocked)
            assertEquals(R.string.error_completion_lines_need_approval, model.state.error)
            assertTrue(model.state.pending.isEmpty())
            newer.set(true)
            harness.act { model.bind(harness.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(3)), WorkHost({}, {}, {})) }
            harness.waitFor {
                !model.state.busy &&
                    model.state.rules
                        ?.work
                        ?.revision == 3
            }
            assertTrue(model.state.blocked.isEmpty())
            complete()
            assertEquals(setOf(line), model.state.blocked)
            harness.act { model.reload() }
            harness.waitFor { !model.state.busy }
            assertTrue(model.state.blocked.isEmpty())
        }
    }

    @Test
    fun losingAccessClearsVisibleDataAndCallsJobEviction() {
        val reads = AtomicInteger()
        JobsHarness("Mechanic") { request ->
            when (route(request)) {
                "GET /api/favourites" -> {
                    json(200, "[]")
                }

                "GET $path/work" -> {
                    if (reads.incrementAndGet() == 1) json(200, workJson(prices = false)) else json(404, """{"code":"Job.NotFound"}""")
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            val model = start(harness)
            harness.act {
                model.edit(ItemEditor(item = ItemDraft(description = "private")))
                model.reload()
            }
            harness.waitFor { observed.get() == -1 }
            assertNull(model.state.rules)
            assertNull(model.state.draft)
        }
    }

    @Test
    fun applyingMyChangeAfterAReviewReturnsToTheItemFormNotThePicker() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, "[]")
                "GET $path/work" -> json(200, workJson(if (reads.incrementAndGet() == 1) 2 else 3))
                else -> null
            }
        }.use { harness ->
            val model = start(harness)
            val draft = ItemEditor(item = ItemDraft(description = "Coolant", unit = "l"), picking = true)
            harness.act {
                model.edit(draft)
                model.bind(harness.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(3)), WorkHost({}, {}, {}))
            }
            harness.waitFor {
                !model.state.busy &&
                    model.state.rules
                        ?.work
                        ?.revision == 3
            }
            assertTrue(model.state.review)
            harness.act { model.reviewed(true) }
            assertEquals(draft.copy(picking = false), model.state.draft)
            assertFalse(model.state.review)
        }
    }

    @Test
    fun deliveredOrCancelledDetailRetiresTheEditorEvenWhenTheWorkReadFails() {
        for (status in listOf("Delivered", "Cancelled")) {
            val reads = AtomicInteger()
            JobsHarness { request ->
                when (route(request)) {
                    "GET /api/favourites" -> json(200, "[]")
                    "GET $path/work" -> if (reads.incrementAndGet() == 1) json(200, workJson()) else json(503, "{}")
                    else -> null
                }
            }.use { harness ->
                val model = start(harness)
                val closed = garageJson.decodeFromString<JobDetailDto>(detailJson(3, status = status, allowed = emptyList()))
                harness.act {
                    model.edit(ItemEditor(item = ItemDraft(description = "Coolant", unit = "l")))
                    model.bind(harness.workspace, closed, WorkHost({}, {}, {}))
                }
                harness.waitFor { !model.state.busy }
                assertNull(status, model.state.rules)
                assertNull(status, model.state.draft)
            }
        }
    }

    @Test
    fun uncertainUnkeyedWriteAsksForReviewWithoutClaimingAConflict() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/favourites" -> json(200, "[]")
                "GET $path/work" -> json(200, workJson())
                "POST $path/lines" -> json(500, "{}")
                else -> null
            }
        }.use { harness ->
            val model = start(harness)
            harness.act {
                model.edit(ItemEditor(item = ItemDraft(description = "Coolant", unit = "l")))
                model.save("en")
            }
            harness.waitFor { !model.state.busy }
            assertTrue(model.state.review)
            assertTrue(model.state.unconfirmed)
            harness.act { model.dismiss() }
            assertFalse(model.state.unconfirmed)
        }
    }
}
