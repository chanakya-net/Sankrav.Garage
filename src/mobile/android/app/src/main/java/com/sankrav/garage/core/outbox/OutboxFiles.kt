package com.sankrav.garage.core.outbox

import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.storage.StorageFailure
import java.io.File
import java.security.MessageDigest

/** No owner identifiers or job/customer text in platform task names or file names. */
internal fun MemberScope.bucket(): String =
    MessageDigest
        .getInstance("SHA-256")
        .digest("$ownerKey:$memberId".encodeToByteArray())
        .toHexString()

internal class OutboxFiles(
    private val root: File,
) {
    fun full(item: OutboxItem) = File(root, requireNotNull(item.photoFilePath))

    fun preview(item: OutboxItem) = File(root, requireNotNull(item.previewFilePath))

    fun raw(item: OutboxItem) = File(full(item).parentFile, "${item.id}.raw")

    fun createDirectory(item: OutboxItem) {
        val directory = requireNotNull(full(item).parentFile)
        if (!directory.mkdirs() && !directory.isDirectory) throw StorageFailure()
    }

    fun remove(item: OutboxItem) {
        if (item.itemType != OutboxType.PHOTO) return
        raw(item).delete()
        File(raw(item).path + ".tmp").delete()
        removeOutputs(item)
    }

    fun removeOutputs(item: OutboxItem) {
        listOf(full(item), preview(item)).forEach {
            it.delete()
            File(it.path + ".tmp").delete()
        }
    }

    /** Called during process startup before accepting any capture. Never sweep while writers are active. */
    fun sweep(photos: List<OutboxItem>) {
        val live =
            photos.flatMapTo(hashSetOf()) { item ->
                when {
                    item.sha256Hex != null -> listOf(full(item), preview(item))
                    item.state == OutboxState.PREPARING || item.state == OutboxState.BLOCKED -> listOf(raw(item))
                    else -> emptyList()
                }
            }
        root.walkBottomUp().filter { it != root && it !in live }.forEach { it.delete() }
    }

    fun ready(item: OutboxItem): Boolean =
        item.sha256Hex != null &&
            full(item).length() == item.bytes?.toLong() &&
            preview(item).length() in 1..MAX_PREVIEW &&
            full(item).length() in 1..MAX_FULL

    companion object {
        private const val MAX_FULL = 2_097_152L
        private const val MAX_PREVIEW = 204_800L
    }
}
