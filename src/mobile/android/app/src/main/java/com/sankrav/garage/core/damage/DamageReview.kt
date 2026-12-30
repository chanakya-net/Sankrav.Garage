package com.sankrav.garage.core.damage

import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.PhotoReview
import com.sankrav.garage.core.photos.decodePhoto
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.io.File
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap

/**
 * Possible damage that a person has to confirm before it is drawn into the photo. Kept in memory only: after a
 * restart a photo goes out with its sure marks.
 */
internal class DamageReview(
    private val detector: DamageDetector,
) : PhotoReview {
    override val answerMs = 600_000L
    private val found = MutableStateFlow(emptyMap<String, List<DamageOval>>())
    private val looking = MutableStateFlow(emptySet<String>())
    private val confirmed = ConcurrentHashMap<String, List<DamageOval>>()

    /** The marks to ask about, by photo. */
    val questions = found.asStateFlow()

    /** The photos being looked at now. */
    val checking = looking.asStateFlow()

    override fun wants(item: OutboxItem) = detector.checks(item.photoKind)

    override suspend fun look(
        item: OutboxItem,
        raw: File,
    ): (() -> Unit)? {
        looking.update { it + item.id }
        try {
            val photo = decodePhoto(raw)
            val marks =
                try {
                    detector.possible(photo)
                } finally {
                    photo.recycle()
                }
            if (marks.isEmpty()) return null
            return { found.update { it + (item.id to marks) } }
        } catch (_: DamageUnavailable) {
            return null
        } catch (_: IOException) {
            return null
        } finally {
            looking.update { it - item.id }
        }
    }

    override fun forget(id: String) {
        found.update { it - id }
        confirmed.remove(id)
    }

    /** Closes the question. What was confirmed is kept until the photo has been encoded again, even across a sign-out. */
    fun confirm(
        id: String,
        marks: List<DamageOval>,
    ) {
        if (marks.isNotEmpty()) confirmed[id] = marks
        found.update { it - id }
    }

    fun confirmed(id: String): List<DamageOval> = confirmed[id].orEmpty()
}
