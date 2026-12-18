package com.sankrav.garage.core.documents

import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.core.content.FileProvider
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.storage.StorageFailure
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.UUID
import java.util.concurrent.CancellationException
import java.util.concurrent.ConcurrentHashMap

/** Hands out and withdraws temporary read access to one private file. */
internal interface UriGrants {
    fun grant(file: File): Uri

    fun revoke(uri: Uri)
}

private class ProviderGrants(
    context: Context,
) : UriGrants {
    private val app = context.applicationContext

    override fun grant(file: File): Uri = FileProvider.getUriForFile(app, app.packageName + PdfStore.AUTHORITY_SUFFIX, file)

    override fun revoke(uri: Uri) = app.revokeUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
}

/**
 * Private PDF copies under cacheDir/pdfs/<documentId>/ (SPEC 4.6). Never public storage. Each document has its own
 * folder, so two versions with the same job number never share a file. Startup, a workspace change and sign-out delete
 * every copy and revoke every read grant handed to a viewer or the print service.
 */
internal class PdfStore(
    private val root: File,
    private val grants: UriGrants,
    val maxBytes: Long = MAX_BYTES,
) : SessionParticipant {
    private val granted = ConcurrentHashMap.newKeySet<Uri>()
    private val lock = Any()

    /** Moves on with every [clear], so a save started before it can never publish a file after it. */
    @Volatile
    private var generation = 0L

    /**
     * Writes [input] to the document's folder through a temporary file, replacing an earlier copy. Stops reading as soon
     * as the body passes [maxBytes] (a ProtocolFailure, so an oversized reply never fills the cache) or [active] turns
     * false or the store is cleared (a CancellationException). An IOException from [input] is the network's and is
     * rethrown as it is; only a failure writing the private copy is a StorageFailure.
     */
    fun save(
        documentId: String,
        fileName: String,
        input: InputStream,
        active: () -> Boolean = { true },
    ): File {
        require(documentId.matches(ID) && fileName.matches(NAME)) { "Invalid PDF name" }
        val folder = File(root, documentId.lowercase())
        val partial = File(folder, ".${UUID.randomUUID()}.part")
        val source = Source(input)
        val started = generation
        try {
            open(folder, partial, started).use { output ->
                val bytes =
                    copyBounded(source, output, maxBytes) { !active() || generation != started }
                        ?: throw CancellationException("PDF download stopped")
                if (bytes <= 0L || bytes > maxBytes) throw ProtocolFailure()
                output.fd.sync()
            }
            return publish(partial, File(folder, fileName), started)
        } catch (error: IOException) {
            if (source.failed) throw error
            throw StorageFailure()
        } finally {
            partial.delete()
        }
    }

    private fun open(
        folder: File,
        partial: File,
        started: Long,
    ): FileOutputStream =
        synchronized(lock) {
            if (generation != started) throw CancellationException("PDF cache cleared")
            if (!folder.isDirectory && !folder.mkdirs()) throw StorageFailure()
            FileOutputStream(partial)
        }

    private fun publish(
        partial: File,
        target: File,
        started: Long,
    ): File =
        synchronized(lock) {
            if (generation != started) throw CancellationException("PDF cache cleared")
            if (!partial.renameTo(target)) throw StorageFailure()
            target
        }

    /** A content URI the selected viewer may read until [revokeAll]. */
    fun share(file: File): Uri {
        require(file.canonicalPath.startsWith(root.canonicalPath + File.separator)) { "Outside the PDF cache" }
        val uri = grants.grant(file)
        granted += uri
        return uri
    }

    fun revokeAll() {
        for (uri in granted.toList()) {
            grants.revoke(uri)
            granted -= uri
        }
    }

    /** Removes every private copy and grant, and stops any save in progress. Safe to call repeatedly and at startup. */
    fun clear() =
        synchronized(lock) {
            generation++
            revokeAll()
            if (root.exists() && !root.deleteRecursively()) throw StorageFailure()
        }

    override suspend fun clearAccount(userId: String) = clear()

    override suspend fun leaveWorkspace(workspace: Workspace) = clear()

    companion object {
        const val DIRECTORY = "pdfs"

        fun create(context: Context) = PdfStore(File(context.applicationContext.cacheDir, DIRECTORY), ProviderGrants(context))

        const val AUTHORITY_SUFFIX = ".fileprovider"
        const val MAX_BYTES = 40L * 1024 * 1024
        private val ID = Regex("[0-9a-fA-F-]{36}")
        private val NAME = Regex("[A-Za-z0-9-]+\\.pdf")
    }
}

/** Remembers whether reading the body failed, so a network error is not mistaken for a full disk. */
private class Source(
    private val input: InputStream,
) : InputStream() {
    @Volatile
    var failed = false
        private set

    override fun read(): Int = guard { input.read() }

    override fun read(
        b: ByteArray,
        off: Int,
        len: Int,
    ): Int = guard { input.read(b, off, len) }

    private inline fun guard(block: () -> Int): Int =
        try {
            block()
        } catch (error: IOException) {
            failed = true
            throw error
        }
}

/**
 * Copies [input] to [output] until the end of the input, until more than [limit] bytes arrive (returning a count over
 * [limit] without writing the excess) or until [cancelled] says to stop (returning null).
 */
internal fun copyBounded(
    input: InputStream,
    output: OutputStream,
    limit: Long = Long.MAX_VALUE,
    cancelled: () -> Boolean = { false },
): Long? {
    val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
    var total = 0L
    while (true) {
        if (cancelled()) return null
        val read = input.read(buffer)
        if (read < 0) return total
        total += read
        if (total > limit) return total
        output.write(buffer, 0, read)
    }
}
