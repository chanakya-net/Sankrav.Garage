package com.sankrav.garage.core.documents

import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.CancellationSignal
import android.os.ParcelFileDescriptor
import android.os.PersistableBundle
import android.print.PageRange
import android.print.PrintAttributes
import android.print.PrintDocumentAdapter
import android.print.PrintDocumentInfo
import android.print.PrintManager
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException

/** Platform hand-offs for a downloaded PDF and a created link. Each returns false when nothing could handle it. */
internal object PdfActions {
    /** The system viewer gets temporary read access to this one file only. */
    fun view(
        context: Context,
        uri: Uri,
    ): Boolean {
        val intent =
            Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, PDF)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_DOCUMENT)
        return launch(context, intent)
    }

    fun printPdf(
        context: Context,
        file: File,
        jobName: String,
    ): Boolean {
        val manager = context.getSystemService(PrintManager::class.java) ?: return false
        // PrintManager.print starts a system print job; it is not logging. A reference keeps the name explicit.
        val startJob = manager::print
        val job = startJob(jobName, FileAdapter(file, jobName), PrintAttributes.Builder().build())
        return !job.isFailed
    }

    /**
     * Shares the link URL only, never the PDF or access code. The chooser reports a selected target through a private
     * broadcast carrying [token]; dismissing the chooser reports nothing.
     */
    fun shareLink(
        context: Context,
        url: String,
        title: String,
        token: String,
    ): Boolean {
        val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, url)
        val callback = Intent(context, ShareTargetReceiver::class.java).setPackage(context.packageName).putExtra(TOKEN, token)
        // The chooser must add the chosen component, so this explicit, package-bound intent is mutable.
        val pending =
            PendingIntent.getBroadcast(
                context,
                token.hashCode(),
                callback,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_ONE_SHOT,
            )
        return launch(context, Intent.createChooser(send, title, pending.intentSender))
    }

    /** Copies the link as sensitive content so the clipboard preview does not show it. */
    fun copyLink(
        context: Context,
        label: String,
        url: String,
    ): Boolean {
        val clipboard = context.getSystemService(ClipboardManager::class.java) ?: return false
        val clip = ClipData.newPlainText(label, url)
        clip.description.extras = PersistableBundle().apply { putBoolean(ClipDescription.EXTRA_IS_SENSITIVE, true) }
        clipboard.setPrimaryClip(clip)
        return true
    }

    private fun launch(
        context: Context,
        intent: Intent,
    ): Boolean =
        try {
            context.startActivity(intent)
            true
        } catch (_: ActivityNotFoundException) {
            false
        }

    const val PDF = "application/pdf"
    const val TOKEN = "com.sankrav.garage.share.TOKEN"
}

/** Receives the chooser's confirmation that a share target was selected. */
internal class ShareTargetReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        val token = intent.getStringExtra(PdfActions.TOKEN) ?: return
        if (intent.hasExtra(Intent.EXTRA_CHOSEN_COMPONENT)) ShareSelections.emit(token)
    }
}

/** Process-wide relay from [ShareTargetReceiver] to the screen that created the link. Tokens are random per share. */
internal object ShareSelections {
    private val events = MutableSharedFlow<String>(extraBufferCapacity = 8)
    val selected: SharedFlow<String> = events.asSharedFlow()

    fun emit(token: String) {
        events.tryEmit(token)
    }
}

private class FileAdapter(
    private val file: File,
    private val name: String,
) : PrintDocumentAdapter() {
    override fun onLayout(
        oldAttributes: PrintAttributes?,
        newAttributes: PrintAttributes,
        cancellationSignal: CancellationSignal?,
        callback: LayoutResultCallback,
        extras: Bundle?,
    ) {
        if (cancellationSignal?.isCanceled == true) return callback.onLayoutCancelled()
        val info = PrintDocumentInfo.Builder(name).setContentType(PrintDocumentInfo.CONTENT_TYPE_DOCUMENT).build()
        callback.onLayoutFinished(info, oldAttributes != newAttributes)
    }

    private val writer = Executors.newSingleThreadExecutor { task -> Thread(task, "pdf-print").apply { isDaemon = true } }

    /** Called on the main thread, so the copy runs on [writer] and stops as soon as the print service cancels. */
    override fun onWrite(
        pages: Array<out PageRange>,
        destination: ParcelFileDescriptor,
        cancellationSignal: CancellationSignal?,
        callback: WriteResultCallback,
    ) {
        try {
            writer.execute { write(destination, cancellationSignal, callback) }
        } catch (_: RejectedExecutionException) {
            // The print job already finished; nobody is waiting for this page any more.
            callback.onWriteCancelled()
        }
    }

    private fun write(
        destination: ParcelFileDescriptor,
        signal: CancellationSignal?,
        callback: WriteResultCallback,
    ) {
        val cancelled = { signal?.isCanceled == true }
        if (cancelled()) return callback.onWriteCancelled()
        try {
            val copied = copy(destination, cancelled)
            if (copied == null) callback.onWriteCancelled() else callback.onWriteFinished(arrayOf(PageRange.ALL_PAGES))
        } catch (_: IOException) {
            // A cancelled job closes its pipe, which surfaces here as a broken pipe rather than a failure.
            if (cancelled()) callback.onWriteCancelled() else callback.onWriteFailed(null)
        }
    }

    /** Returns null when the print service cancelled part way. */
    private fun copy(
        destination: ParcelFileDescriptor,
        cancelled: () -> Boolean,
    ): Long? =
        FileInputStream(file).use { input ->
            FileOutputStream(destination.fileDescriptor).use { output -> copyBounded(input, output, cancelled = cancelled) }
        }

    override fun onFinish() = writer.shutdown()
}
