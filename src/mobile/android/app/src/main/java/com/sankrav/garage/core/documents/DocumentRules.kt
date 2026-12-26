package com.sankrav.garage.core.documents

import java.time.Instant

/** What staff see for a link (SPEC Screen 13). Ended states win over a lock. */
internal enum class LinkStatus {
    Active,
    Locked,
    Expired,
    DeletedAfterDelivery,
    Revoked,
}

internal object DocumentRules {
    const val MIN_DAYS = 1
    const val MAX_DAYS = 60
    val SUPPORTED_LANGUAGES = listOf("en-IN", "bn-IN", "gu-IN", "hi-IN", "kn-IN", "ml-IN", "mr-IN", "ta-IN", "te-IN")
    private val EMAIL = Regex("^[^\\s@]+@[^\\s@]+\\.[^\\s@]+$")
    private const val MAX_EMAIL = 254

    /** Mirrors the web client: revoked, ended after delivery and expired before any lock. */
    fun status(
        link: DocumentLinkDto,
        now: Instant,
    ): LinkStatus {
        val pastDue = !link.endsAt.isAfter(now)
        return when {
            link.endReason == LinkEndReason.Revoked || link.revokedAt != null -> LinkStatus.Revoked
            link.endReason == LinkEndReason.Delivered -> LinkStatus.DeletedAfterDelivery
            link.endReason != null || link.endedAt != null || pastDue -> ended(link)
            link.isLocked -> LinkStatus.Locked
            else -> LinkStatus.Active
        }
    }

    private fun ended(link: DocumentLinkDto) =
        if (link.deleteAfterDeliveryDays != null && link.endsAt.isBefore(link.expiresAt)) {
            LinkStatus.DeletedAfterDelivery
        } else {
            LinkStatus.Expired
        }

    /** Resend and revoke are offered only on live links. */
    fun live(
        link: DocumentLinkDto,
        now: Instant,
    ) = link.endedAt == null && link.revokedAt == null && link.endReason == null && link.endsAt.isAfter(now)

    /** A timed lock lifts on its own; a daily limit waits for a new code. */
    fun lockedUntilResend(link: DocumentLinkDto) = link.isLocked && link.lockedUntilResend

    fun validDays(days: Int?) = days != null && days in MIN_DAYS..MAX_DAYS

    fun validEmail(email: String): Boolean {
        val trimmed = email.trim()
        return trimmed.length <= MAX_EMAIL && EMAIL.matches(trimmed)
    }

    /** Matches the web client: an email carries '@'; a phone number sent over WhatsApp does not. */
    fun isSentByWhatsApp(recipientMasked: String): Boolean = !recipientMasked.contains('@')

    fun language(preferred: String?): String = SUPPORTED_LANGUAGES.firstOrNull { it.equals(preferred, ignoreCase = true) } ?: "en-IN"

    /** The server filename: {prefix}-{safeJob}-v{n}.pdf with ASCII letters, digits and hyphens from the job number. */
    fun fileName(
        kind: DocumentKind,
        jobNumber: String,
        version: Int,
    ): String {
        val prefix =
            when (kind) {
                DocumentKind.Estimate -> "estimate"
                DocumentKind.Completion -> "completion-summary"
                DocumentKind.Intake, DocumentKind.Unknown -> "intake-receipt"
            }
        val safe = jobNumber.filter { (it in 'a'..'z') || (it in 'A'..'Z') || (it in '0'..'9') || it == '-' }.ifEmpty { "job" }
        return "$prefix-$safe-v$version.pdf"
    }
}
