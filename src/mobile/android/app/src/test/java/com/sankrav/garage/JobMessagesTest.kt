package com.sankrav.garage

import com.sankrav.garage.core.api.JobMessageBlock
import com.sankrav.garage.core.api.JobMessageKind
import com.sankrav.garage.core.api.JobMessageStatus
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.features.jobs.Load
import com.sankrav.garage.features.jobs.MessagesState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/** A press sends one message, a lost reply never sends it twice, and a held back message can be stopped. */
internal class JobMessagesTest {
    private val path = "/api/jobs/$JOB_ID/messages"
    private val sent = CopyOnWriteArrayList<String>()
    private val reads = AtomicInteger()
    private val corrected = AtomicBoolean()
    private val customer = "/api/customers/$CUSTOMER"

    private fun messagesJson(
        blocked: String?,
        status: String? = null,
    ): String {
        val key = if (corrected.get()) "key-2" else "key-1"
        val reason = blocked?.let { "\"$it\"" } ?: "null"
        val message =
            status?.let {
                """{"id":"m1","kind":"JobReceived","status":"$it","outcome":null,"recipientPhone":"+919876543210",
                "requestedByName":"Asha","requestedAt":"2026-12-24T05:00:00Z","updatedAt":"2026-12-24T05:00:00Z"}"""
            }
        return """{"enabled":true,"recipientPhone":"+919876543210","recipientKey":"$key",
            "options":[{"kind":"JobReceived","blocked":$reason}],"messages":[${message.orEmpty()}]}"""
    }

    private fun harness(
        read: (Int) -> MockResponse = { json(200, messagesJson(null)) },
        post: (Int) -> MockResponse,
    ) = JobsHarness { request ->
        when (route(request)) {
            "GET /api/jobs" -> {
                json(200, bookJson(listOf(summaryJson(JOB_ID))))
            }

            "GET /api/jobs/$JOB_ID" -> {
                json(200, detailJson(3))
            }

            "GET /api/jobs/$JOB_ID/history" -> {
                json(200, historyJson())
            }

            "GET $customer" -> {
                json(200, customerJson("+91 98765 43210"))
            }

            "PATCH $customer" -> {
                corrected.set(true)
                json(200, customerJson("+91 90000 22222"))
            }

            "GET $path" -> {
                read(reads.incrementAndGet())
            }

            "POST $path" -> {
                val key = if (corrected.get()) "key-2" else "key-1"
                assertTrue(checkNotNull(request.body).utf8().contains("\"recipientKey\":\"$key\""))
                sent += messageId(request)
                post(sent.size)
            }

            "POST $path/m2/stop" -> {
                sent += "stop"
                post(sent.size)
            }

            else -> {
                null
            }
        }
    }

    private fun customerJson(phone: String) =
        """{"id":"$CUSTOMER","name":"Ravi Kumar","phone":"$phone","createdAt":"2026-12-01T10:00:00+00:00","vehicles":[]}"""

    private fun heldJson(
        status: String,
        until: String?,
    ): String {
        val leaves = until?.let { "\"$it\"" } ?: "null"
        return """{"enabled":true,"recipientPhone":"+919876543210","recipientKey":"key-1","options":[],
            "messages":[{"id":"m2","kind":"JobCancelled","status":"$status","recipientPhone":"+919876543210",
            "requestedByName":"Asha","requestedAt":"2026-12-24T05:00:00Z","stoppableUntil":$leaves}]}"""
    }

    private fun messageId(request: RecordedRequest): String =
        checkNotNull(Regex("\"messageId\":\"([^\"]+)\"").find(checkNotNull(request.body).utf8())).groupValues[1]

    /** Opens the job and follows its messages as the Intake tab does. */
    private fun JobsHarness.opened(block: () -> Unit) {
        bind()
        act { select(JOB_ID) }
        await { it.detail?.job != null && it.detail.history is Load.Ready }
        val screen = CoroutineScope(Dispatchers.Default)
        try {
            screen.launch { model.messages.follow(workspace, JOB_ID) }
            settled { it.view != null }
            block()
        } finally {
            screen.cancel()
        }
    }

    private fun JobsHarness.settled(condition: (MessagesState) -> Boolean): MessagesState {
        waitFor { condition(model.messages.state.value) }
        return model.messages.state.value
    }

    private fun JobsHarness.press(): MessagesState {
        val current = workspace
        val key = checkNotNull(checkNotNull(model.messages.state.value.view).recipientKey)
        act { messages.send(current, JOB_ID, JobMessageKind.JobReceived, key) }
        return settled { !it.sending }
    }

    @Test
    fun openingTheJobSendsNothingAndThePressSendsOnce() {
        harness { json(202, messagesJson("AlreadySent", "Waiting")) }.use { harness ->
            harness.opened {
                assertTrue(sent.isEmpty())
                val workspace = harness.workspace
                harness.act {
                    messages.send(workspace, JOB_ID, JobMessageKind.JobReceived, "key-1")
                    messages.send(workspace, JOB_ID, JobMessageKind.JobReceived, "key-1")
                }
                val view = checkNotNull(harness.settled { it.view?.messages?.isNotEmpty() == true }.view)
                assertEquals(1, sent.size)
                assertEquals(JobMessageStatus.Waiting, view.messages.single().status)
                assertEquals(JobMessageBlock.AlreadySent, view.options.single().blocked)
            }
        }
    }

    @Test
    fun aLostReplyRepeatsTheSameIdAndARefusalStartsANewOne() {
        val refusal = """{"code":"Message.PhoneNotIndian"}"""
        harness { attempt -> if (attempt == 2) json(409, refusal) else json(500, "{}") }.use { harness ->
            harness.opened {
                harness.press()
                assertEquals(R.string.error_message_phone_not_indian, harness.press().problem?.message)
                harness.press()
                assertEquals(3, sent.size)
                assertEquals(sent[0], sent[1])
                assertNotEquals(sent[1], sent[2])
            }
        }
    }

    @Test
    fun aReadStartedBeforeTheMessageDoesNotHideIt() {
        val release = CountDownLatch(1)
        val read = { count: Int ->
            if (count == 2) release.await(5, TimeUnit.SECONDS)
            json(200, messagesJson(null))
        }
        harness(read) { json(202, messagesJson("AlreadySent", "Failed")) }.use { harness ->
            harness.opened {
                val again = CoroutineScope(Dispatchers.Default)
                val current = harness.workspace
                val late = again.launch { harness.model.messages.follow(current, JOB_ID) }
                harness.waitFor { reads.get() == 2 }
                harness.press()
                release.countDown()
                Thread.sleep(300)
                late.cancel()
                val view = checkNotNull(harness.model.messages.state.value.view)
                assertEquals(1, view.messages.size)
            }
        }
    }

    /** The job itself keeps the number of the day it came in, so it comes back unchanged. */
    @Test
    fun aCorrectedNumberIsOfferedAndGetsARequestOfItsOwn() {
        harness { json(500, "{}") }.use { harness ->
            harness.opened {
                harness.press()
                val current = harness.workspace
                harness.act { customer.open(current, checkNotNull(state.value.detail?.job)) {} }
                harness.waitFor { harness.model.customer.sheet.value != null }
                harness.act {
                    val editor = checkNotNull(customer.editor)
                    editor.changeCustomer(CustomerForm("Ravi Kumar", "9000022222"))
                    editor.saveEdit()
                }
                harness.settled { it.view?.recipientKey == "key-2" }
                // A press on the button that still showed the old number.
                harness.act { messages.send(current, JOB_ID, JobMessageKind.JobReceived, "key-1") }
                assertEquals(1, sent.size)
                harness.press()
                assertEquals(2, sent.size)
                assertNotEquals(sent[0], sent[1])
            }
        }
    }

    @Test
    fun savingTheCustomersAnswerOffersTheMessageAgain() {
        val read = { count: Int -> json(200, messagesJson("ConsentMissing".takeIf { count > 1 && !corrected.get() })) }
        harness(read) { json(409, """{"code":"Message.ConsentMissing"}""") }.use { harness ->
            harness.opened {
                assertEquals(R.string.error_message_consent_missing, harness.press().problem?.message)
                harness.settled { state -> state.view?.options?.any { it.blocked == JobMessageBlock.ConsentMissing } == true }
                val current = harness.workspace
                harness.act { customer.open(current, checkNotNull(state.value.detail?.job)) {} }
                harness.waitFor { harness.model.customer.sheet.value != null }
                harness.act { checkNotNull(customer.editor).saveEdit() }
                val state = harness.settled { it.view?.recipientKey == "key-2" }
                val option = checkNotNull(state.view).options.single()
                assertNull(option.blocked)
                assertNull(state.problem)
                assertEquals(1, sent.size)
            }
        }
    }

    @Test
    fun aReadStartedBeforeARefusalDoesNotBringTheOldNumberBack() {
        val release = CountDownLatch(1)
        val read = { count: Int ->
            val old = json(200, messagesJson(null))
            if (count == 2) release.await(5, TimeUnit.SECONDS)
            old
        }
        val refuse = { _: Int ->
            corrected.set(true)
            json(409, """{"code":"Message.RecipientChanged"}""")
        }
        harness(read, refuse).use { harness ->
            harness.opened {
                val again = CoroutineScope(Dispatchers.Default)
                val current = harness.workspace
                val late = again.launch { harness.model.messages.follow(current, JOB_ID) }
                harness.waitFor { reads.get() == 2 }
                harness.press()
                harness.settled { it.view?.recipientKey == "key-2" }
                release.countDown()
                Thread.sleep(300)
                late.cancel()
                val view = checkNotNull(harness.model.messages.state.value.view)
                assertEquals("key-2", view.recipientKey)
            }
        }
    }

    @Test
    fun anUnconfirmedMessageIsStillFollowed() {
        val read = { count: Int -> json(200, messagesJson("AlreadySent", if (count == 1) "Unconfirmed" else "Delivered")) }
        harness(read) { json(500, "{}") }.use { harness ->
            harness.opened {
                // The status is read every five seconds, as long as the harness waits.
                Thread.sleep(2_000)
                harness.settled { state -> state.view?.messages?.any { it.status == JobMessageStatus.Delivered } == true }
            }
        }
    }

    @Test
    fun aFirstReadWithoutAnAnswerIsRepeated() {
        val read = { count: Int -> if (count == 1) json(503, "{}") else json(200, messagesJson(null)) }
        harness(read) { json(500, "{}") }.use { harness ->
            harness.bind()
            harness.act { select(JOB_ID) }
            harness.await { it.detail?.job != null && it.detail.history is Load.Ready }
            val screen = CoroutineScope(Dispatchers.Default)
            try {
                screen.launch { harness.model.messages.follow(harness.workspace, JOB_ID) }
                Thread.sleep(2_000)
                harness.settled { it.view != null }
                assertEquals(2, reads.get())
            } finally {
                screen.cancel()
            }
        }
    }

    @Test
    fun aHeldBackMessageIsStoppedOnceAndNotAskedAboutEveryFewSeconds() {
        val until = Instant.now().plusSeconds(300).toString()
        harness({ json(200, heldJson("Waiting", until)) }) { json(200, heldJson("Stopped", null)) }.use { harness ->
            harness.opened {
                Thread.sleep(6_000)
                assertEquals(1, reads.get())
                val current = harness.workspace
                harness.act {
                    messages.stop(current, JOB_ID, "m2")
                    messages.stop(current, JOB_ID, "m2")
                }
                val message = checkNotNull(harness.settled { !it.sending }.view).messages.single()
                assertEquals(JobMessageStatus.Stopped, message.status)
                assertEquals(JobMessageKind.JobCancelled, message.kind)
                assertNull(message.stoppableUntil)
                assertEquals(1, sent.size)
            }
        }
    }

    @Test
    fun aMessageThatLeftFirstCannotBeStoppedAndTheScreenShowsIt() {
        val until = Instant.now().plusSeconds(300).toString()
        val read = { count: Int -> json(200, if (count == 1) heldJson("Waiting", until) else heldJson("Read", null)) }
        harness(read) { json(409, """{"code":"Message.TooLateToStop"}""") }.use { harness ->
            harness.opened {
                val current = harness.workspace
                harness.act { messages.stop(current, JOB_ID, "m2") }
                val state = harness.settled { now -> now.view?.messages?.any { it.status == JobMessageStatus.Read } == true }
                assertEquals(R.string.error_message_too_late_to_stop, state.problem?.message)
            }
        }
    }

    @Test
    fun closingTheJobForgetsItsMessages() {
        harness { json(500, "{}") }.use { harness ->
            harness.opened {
                harness.act { closeJob() }
                assertNull(harness.model.messages.state.value.view)
            }
        }
    }
}
