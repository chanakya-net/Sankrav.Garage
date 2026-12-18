package com.sankrav.garage

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.Deadline
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.documents.PdfActions
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import okio.Buffer
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.TimeUnit

internal class DocumentDownloadTest {
    @Test
    fun cancellingTheCallerStopsAStalledDownloadPromptly() {
        val server = MockWebServer()
        server.start()
        server.enqueue(
            MockResponse
                .Builder()
                .code(200)
                .addHeader("Content-Type", PdfActions.PDF)
                .body(Buffer().write(ByteArray(BODY_BYTES)))
                .throttleBody(SLOW_BYTES, 1, TimeUnit.SECONDS)
                .build(),
        )
        val api = GarageApi(server.url("/api/").toString(), "test")
        val call = ApiCall(Verb.Get, "documents/$DOC_ID/pdf", deadline = Deadline.Document)
        try {
            runBlocking(Dispatchers.Default) {
                var started = false
                val download =
                    async {
                        api.stream(call, PdfActions.PDF, Long.MAX_VALUE) { input ->
                            started = true
                            input.readBytes()
                        }
                    }
                while (!started) delay(POLL_MS)
                delay(POLL_MS)
                val before = System.nanoTime()
                download.cancelAndJoin()
                assertTrue(download.isCancelled)
                assertTrue(TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - before) < PROMPT_MS)
            }
        } finally {
            server.close()
        }
    }

    private companion object {
        const val BODY_BYTES = 64 * 1024
        const val SLOW_BYTES = 256L
        const val POLL_MS = 50L
        const val PROMPT_MS = 2_000L
    }
}
