package com.sankrav.garage.features.auth

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.sankrav.garage.core.text.TextValue
import java.time.Instant

internal enum class AuthStep {
    SignIn,
    Register,
    Verify,
    ResetRequest,
    ResetConfirm,
    Invitation,
}

/** Each server call that can be rate limited on its own. */
internal enum class AuthAction {
    SignIn,
    Register,
    Verify,
    Resend,
    ResetRequest,
    ResetConfirm,
    Accept,
}

internal enum class AuthField {
    Email,
    Password,
    DisplayName,
    Phone,
    Code,
    Link,
}

internal enum class InvitationStatus {
    /** Ready to accept: as a new account when signed out, or to join when signed in. */
    Ready,

    /** An account exists for the invited email. The token waits in memory while the person signs in. */
    SignInRequired,

    /** The signed-in account is not the invited one. */
    EmailMismatch,

    /** Used, expired or unknown. Only dismissal remains. */
    Expired,
}

/** An invitation waiting for this person. The token is held in memory only and never rendered or logged. */
internal class PendingInvitation(
    val token: String,
    val status: InvitationStatus = InvitationStatus.Ready,
) {
    fun with(status: InvitationStatus) = PendingInvitation(token, status)

    override fun toString() = "PendingInvitation($status)"
}

/**
 * Everything the auth screens render except typed text. [cooldowns] hold the earliest permitted time per action from
 * Retry-After or a resend timer. [targetEmail] is the address the current verification or password reset belongs to.
 */
internal data class AuthUiState(
    val step: AuthStep = AuthStep.SignIn,
    val busy: Boolean = false,
    val remember: Boolean = false,
    val error: TextValue? = null,
    val unverified: Boolean = false,
    val notice: TextValue? = null,
    val fieldErrors: Map<AuthField, TextValue> = emptyMap(),
    val targetEmail: String = "",
    val cooldowns: Map<AuthAction, Instant> = emptyMap(),
    val invitation: PendingInvitation? = null,
)

/**
 * Typed text, held as snapshot state so fields update synchronously while typing. Passwords and codes live only here,
 * in memory, and are cleared after every attempt that leaves the step; nothing is written to saved state.
 */
@Stable
internal class AuthForm {
    var email by mutableStateOf("")
    var password by mutableStateOf("")
    var displayName by mutableStateOf("")
    var phone by mutableStateOf("")
    var code by mutableStateOf("")
    var link by mutableStateOf("")

    fun clearSecrets() {
        password = ""
        code = ""
        link = ""
    }

    fun clear() {
        clearSecrets()
        email = ""
        displayName = ""
        phone = ""
    }
}
