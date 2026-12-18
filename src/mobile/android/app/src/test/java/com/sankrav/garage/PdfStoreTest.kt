package com.sankrav.garage

import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.documents.PdfStore
import com.sankrav.garage.core.documents.copyBounded
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.InputStream
import java.net.SocketTimeoutException
import java.nio.file.Files
import java.util.concurrent.CancellationException

internal class PdfStoreTest {
    /** An endless body that counts what was read from it and can act part way through. */
    private class Endless(
        private val after: Long = Long.MAX_VALUE,
        private val then: () -> Unit = {},
    ) : InputStream() {
        var served = 0L

        override fun read(): Int {
            served++
            return 0
        }

        override fun read(
            b: ByteArray,
            off: Int,
            len: Int,
        ): Int {
            if (served >= after) then()
            served += len
            return len
        }
    }

    private val root: File = Files.createTempDirectory("pdfs").toFile()

    private fun files() = root.walkTopDown().filter { it.isFile }.toList()

    @Test
    fun aPdfWithinTheLimitIsSavedPrivately() {
        val store = PdfStore(root, NoGrants(), maxBytes = 8)
        val file = store.save(DOC_ID, NAME, ByteArrayInputStream("%PDF-1.7".toByteArray()))
        assertEquals("%PDF-1.7", file.readText())
    }

    @Test
    fun anOversizedPdfWithoutALengthStopsReadingAtTheLimitAndLeavesNothingBehind() {
        val body = Endless()
        assertThrows(ProtocolFailure::class.java) { PdfStore(root, NoGrants(), maxBytes = 1024).save(DOC_ID, NAME, body) }
        assertTrue(body.served <= 1024 + DEFAULT_BUFFER_SIZE)
        assertTrue(files().isEmpty())
    }

    @Test
    fun anEmptyPdfIsTheServersFault() {
        assertThrows(ProtocolFailure::class.java) { PdfStore(root, NoGrants()).save(DOC_ID, NAME, ByteArrayInputStream(ByteArray(0))) }
    }

    @Test
    fun aDroppedConnectionStaysANetworkErrorRatherThanAFullDisk() {
        val timeout = SocketTimeoutException("read timed out")
        val body = Endless(after = 1) { throw timeout }
        val thrown = assertThrows(SocketTimeoutException::class.java) { PdfStore(root, NoGrants()).save(DOC_ID, NAME, body) }
        assertSame(timeout, thrown)
        assertTrue(files().isEmpty())
    }

    @Test
    fun aCancelledDownloadStopsReadingAndLeavesNothingBehind() {
        var active = true
        val body = Endless(after = DEFAULT_BUFFER_SIZE.toLong()) { active = false }
        assertThrows(CancellationException::class.java) { PdfStore(root, NoGrants()).save(DOC_ID, NAME, body) { active } }
        assertTrue(body.served <= 3L * DEFAULT_BUFFER_SIZE)
        assertTrue(files().isEmpty())
    }

    @Test
    fun aClearDuringASaveLeavesNoFileAndIsNotUndone() {
        lateinit var store: PdfStore
        var cleared = false
        val body =
            Endless(after = DEFAULT_BUFFER_SIZE.toLong()) {
                if (!cleared) store.clear()
                cleared = true
            }
        store = PdfStore(root, NoGrants())
        assertThrows(CancellationException::class.java) { store.save(DOC_ID, NAME, body) }
        assertTrue(cleared)
        assertTrue(!root.exists() || files().isEmpty())
    }

    @Test
    fun aCancelledCopyStopsAndReportsNull() {
        val output = ByteArrayOutputStream()
        var checks = 0
        assertNull(copyBounded(Endless(), output) { ++checks > 2 })
        assertEquals(2L * DEFAULT_BUFFER_SIZE, output.size().toLong())
    }

    @Test
    fun anUnboundedCopyReadsToTheEnd() {
        val output = ByteArrayOutputStream()
        assertEquals(5L, copyBounded(ByteArrayInputStream(ByteArray(5)), output))
        assertEquals(5, output.size())
    }

    private companion object {
        const val NAME = "intake-receipt-J-1-v1.pdf"
    }
}
