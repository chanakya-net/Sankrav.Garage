package com.sankrav.garage.core.damage

import android.graphics.Bitmap
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.PhotoReview
import com.sankrav.garage.core.photos.decodePhoto
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.getAndUpdate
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

    /** What the first encoding drew. Drawing the photo again must not lose any of it, even if the model fails then. */
    private val drawn = ConcurrentHashMap<String, List<DamageOval>>()
    private val answered = ConcurrentHashMap<String, Answer>()

    /** The marks to ask about, by photo. */
    val questions = found.asStateFlow()

    /** The photos being looked at now. */
    val checking = looking.asStateFlow()

    override fun wants(item: OutboxItem) = detector.checks(item.photoKind)

    /** Draws the sure marks and those a person confirmed into [photo], which must be mutable. */
    suspend fun mark(
        photo: Bitmap,
        item: OutboxItem,
    ) {
        if (!wants(item)) return
        val sure = drawn[item.id] ?: detector.sure(photo).also { drawn[item.id] = it }
        DamageDrawing.draw(photo, sure + answered[item.id]?.confirmed.orEmpty())
    }

    override suspend fun look(
        item: OutboxItem,
        raw: File,
    ): (() -> Unit)? {
        looking.update { it + item.id }
        try {
            val photo = decodePhoto(raw)
            val marks =
                try {
                    detector.possible(photo, drawn[item.id].orEmpty())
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
        answered.remove(id)
        drawn.remove(id)
    }

    override fun reopen(id: String) {
        val answer = answered.remove(id) ?: return
        found.update { it + (id to answer.asked) }
    }

    /**
     * Closes the question, or returns false if it is closed already. What was confirmed is kept until the photo has
     * been encoded again, even across a sign-out.
     */
    fun confirm(
        id: String,
        marks: List<DamageOval>,
    ): Boolean {
        val asked = found.getAndUpdate { it - id }[id] ?: return false
        answered[id] = Answer(asked, marks)
        return true
    }

    private class Answer(
        val asked: List<DamageOval>,
        val confirmed: List<DamageOval>,
    )
}
