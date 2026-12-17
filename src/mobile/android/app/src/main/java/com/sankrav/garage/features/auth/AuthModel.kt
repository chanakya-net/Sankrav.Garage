package com.sankrav.garage.features.auth

import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.Clock
import java.time.Duration

/**
 * One state owner for sign-in, owner registration, verification, password reset and invitations (screens 1 to 4).
 * It lives above the adaptive layout, so folding, rotation and locale changes keep typed text and never submit.
 * Invitation tokens, passwords and codes stay in memory; only whether the launch invitation was settled is saved.
 */
internal class AuthModel(
    private val auth: AuthRepository,
    private val links: InvitationLinks,
    private val saved: SavedStateHandle,
    private val clock: Clock = Clock.systemUTC(),
) : ViewModel() {
    val form = AuthForm()
    private val mutable = MutableStateFlow(AuthUiState())
    val state: StateFlow<AuthUiState> = mutable.asStateFlow()
    private var attempt = 0L
    private var launchHandled = false
    private val settled = mutableSetOf<String>()

    /** The latest valid invitation that arrived while a call ran; memory only, opened once the call settles. */
    private var arrived: String? = null

    /** Routes the launching intent once per model. After process death it reopens an invitation not yet settled. */
    fun onLaunch(
        link: String?,
        recreated: Boolean,
    ) {
        if (launchHandled) return
        launchHandled = true
        if (link == null || (recreated && saved.get<Boolean>(SETTLED) == true)) return
        openLink(link)
    }

    /** A warm App Link. Repeated taps on the same invitation change nothing. */
    fun onNewLink(link: String?) {
        link?.let(::openLink)
    }

    fun show(step: AuthStep) {
        if (mutable.value.busy) return
        attempt++
        form.clearSecrets()
        mutable.update { it.copy(step = step, error = null, unverified = false, notice = null, fieldErrors = emptyMap()) }
    }

    /** Predictive back: every step returns to Sign In. A pending invitation keeps waiting there. */
    fun back() = show(AuthStep.SignIn)

    fun setRemember(remember: Boolean) = mutable.update { it.copy(remember = remember) }

    fun signIn() {
        val errors = check(AuthField.Email to AuthRules.email(form.email), AuthField.Password to AuthRules.currentPassword(form.password))
        if (errors || blocked(AuthAction.SignIn)) return
        val email = form.email.trim()
        val password = form.password
        submit(AuthAction.SignIn, { failure ->
            form.password = ""
            if (failure is ApiFailure && failure.code == EMAIL_NOT_VERIFIED) {
                mutable.update { it.copy(unverified = true, targetEmail = email) }
            }
        }) {
            auth.signIn(email, password, mutable.value.remember)
            form.password = ""
            ({ this })
        }
    }

    /** Takes the failed attempt's email into verification (screen 2 step 2). */
    fun verifyUnverified() {
        val email = mutable.value.targetEmail
        show(AuthStep.Verify)
        mutable.update { it.copy(targetEmail = email) }
    }

    fun register() {
        val errors =
            check(
                AuthField.DisplayName to AuthRules.name(form.displayName),
                AuthField.Email to AuthRules.email(form.email),
                AuthField.Phone to AuthRules.phone(form.phone),
            )
        if (errors || blocked(AuthAction.Register)) return
        val email = form.email.trim()
        submit(AuthAction.Register) {
            auth.register(form.displayName, email, form.phone)
            form.clearSecrets()
            val next = cooldown(AuthAction.Resend)
            ({ copy(step = AuthStep.Verify, targetEmail = email, cooldowns = cooldowns + next) })
        }
    }

    fun verify() {
        val errors = check(AuthField.Code to AuthRules.code(form.code), AuthField.Password to AuthRules.newPassword(form.password))
        if (errors || blocked(AuthAction.Verify)) return
        val code = form.code.trim()
        val password = form.password
        submit(AuthAction.Verify, { failure -> if ((failure as? ApiFailure)?.code == INVALID_CODE) form.code = "" }) {
            auth.verifyEmail(mutable.value.targetEmail, code, password, mutable.value.remember)
            form.clearSecrets()
            ({ this })
        }
    }

    fun resendVerification() {
        if (blocked(AuthAction.Resend)) return
        val email = mutable.value.targetEmail
        submit(AuthAction.Resend) {
            auth.resendVerification(email)
            val next = cooldown(AuthAction.Resend)
            ({ copy(notice = TextValue.Resource(R.string.auth_verify_subtitle), cooldowns = cooldowns + next) })
        }
    }

    fun requestReset() {
        val email = if (mutable.value.step == AuthStep.ResetConfirm) mutable.value.targetEmail else form.email.trim()
        if (mutable.value.step == AuthStep.ResetRequest && check(AuthField.Email to AuthRules.email(email))) return
        if (blocked(AuthAction.ResetRequest)) return
        submit(AuthAction.ResetRequest) {
            auth.requestPasswordReset(email)
            val next = cooldown(AuthAction.ResetRequest)
            (
                {
                    copy(
                        step = AuthStep.ResetConfirm,
                        targetEmail = email,
                        notice = TextValue.Resource(R.string.auth_reset_sent),
                        cooldowns = cooldowns + next,
                    )
                }
            )
        }
    }

    fun confirmReset() {
        val errors = check(AuthField.Code to AuthRules.code(form.code), AuthField.Password to AuthRules.newPassword(form.password))
        if (errors || blocked(AuthAction.ResetConfirm)) return
        val email = mutable.value.targetEmail
        val code = form.code.trim()
        val password = form.password
        submit(AuthAction.ResetConfirm) {
            auth.confirmPasswordReset(email, code, password)
            form.clearSecrets()
            form.email = email
            ({ copy(step = AuthStep.SignIn, notice = TextValue.Resource(R.string.auth_reset_success)) })
        }
    }

    /** Takes a pasted link or token from the invitation screen. */
    fun submitLink() {
        val token = links.token(form.link)
        if (token == null) {
            mutable.update { it.copy(fieldErrors = mapOf(AuthField.Link to TextValue.Resource(R.string.invitation_invalid_link))) }
            return
        }
        form.link = ""
        receive(token)
    }

    /**
     * Accepts the pending invitation, as the signed-in person or as a new account ([signedIn] false). Without a
     * pending invitation the pasted link or token is read first.
     */
    fun accept(signedIn: Boolean) {
        if (mutable.value.invitation == null && !signedIn) submitLink()
        val invitation = mutable.value.invitation ?: return
        if (invitation.status == InvitationStatus.Expired || blocked(AuthAction.Accept)) return
        val name = form.displayName.trim().takeUnless { signedIn || it.isEmpty() }
        val password = form.password.takeUnless { signedIn || it.isEmpty() }
        val errors =
            check(
                AuthField.DisplayName to name?.let(AuthRules::name),
                AuthField.Password to password?.let(AuthRules::newPassword),
            )
        if (errors) return
        submit(AuthAction.Accept, { failure -> invitationFailed(invitation, failure) }) {
            auth.acceptInvitation(invitation.token, name, password, mutable.value.remember)
            form.clearSecrets()
            settle(invitation.token)
            mutable.update { it.copy(invitation = null, step = AuthStep.SignIn) }
            ({ this })
        }
    }

    /** The invited account already exists: keep the token in memory while the person signs in. */
    fun signInForInvitation() {
        show(AuthStep.SignIn)
        mutable.update { state -> state.copy(invitation = state.invitation?.with(InvitationStatus.SignInRequired)) }
    }

    /** Not now, or the invitation can no longer be used. Clears the token. */
    fun dismissInvitation() {
        if (mutable.value.busy) return
        mutable.value.invitation?.let { settle(it.token) }
        show(AuthStep.SignIn)
        mutable.update { it.copy(invitation = null) }
    }

    /**
     * The account or workspace changed. Drops typed text and stale results. A pending invitation survives sign-in and
     * verification so it resumes before setup or the job book; when a signed-in session ends ([signedOut]: explicit
     * sign-out or expiry) it belongs to the person leaving, so it and its saved reopen marker are dropped and the next
     * person on a shared phone never sees it.
     */
    fun reset(signedOut: Boolean = false) {
        attempt++
        form.clear()
        if (signedOut) {
            arrived = null
            if (mutable.value.invitation != null || saved.get<Boolean>(SETTLED) == false) saved[SETTLED] = true
            mutable.value = AuthUiState()
            return
        }
        val invitation =
            mutable.value.invitation?.let {
                if (it.status ==
                    InvitationStatus.Expired
                ) {
                    it
                } else {
                    it.with(InvitationStatus.Ready)
                }
            }
        mutable.value = AuthUiState(step = if (invitation != null) AuthStep.Invitation else AuthStep.SignIn, invitation = invitation)
    }

    private fun openLink(link: String) {
        val token = links.token(link)
        if (token == null) {
            show(AuthStep.Invitation)
            mutable.update { it.copy(error = TextValue.Resource(R.string.invitation_invalid_link)) }
            return
        }
        receive(token)
    }

    private fun receive(token: String) {
        val current = mutable.value
        if (token in settled || current.invitation?.token == token) return
        if (current.busy) {
            // Sign-in or acceptance is running: keep the newest link and open it once that call settles.
            arrived = token
            return
        }
        saved[SETTLED] = false
        if (current.step != AuthStep.Invitation) show(AuthStep.Invitation)
        mutable.update { it.copy(invitation = PendingInvitation(token), error = null, fieldErrors = emptyMap()) }
    }

    private fun invitationFailed(
        invitation: PendingInvitation,
        failure: Exception,
    ) {
        val status =
            when ((failure as? ApiFailure)?.code) {
                SIGN_IN_REQUIRED -> InvitationStatus.SignInRequired
                EMAIL_MISMATCH -> InvitationStatus.EmailMismatch
                INVALID_OR_EXPIRED -> InvitationStatus.Expired
                else -> return
            }
        if (status == InvitationStatus.Expired) settle(invitation.token)
        mutable.update { state -> state.copy(invitation = state.invitation?.takeIf { it.token == invitation.token }?.with(status)) }
    }

    private fun settle(token: String) {
        settled += token
        saved[SETTLED] = true
    }

    /** Applies field errors; true when any check failed. */
    private fun check(vararg results: Pair<AuthField, TextValue?>): Boolean {
        val errors = results.mapNotNull { (field, error) -> error?.let { field to it } }.toMap()
        mutable.update { it.copy(fieldErrors = errors, error = if (errors.isEmpty()) it.error else null) }
        return errors.isNotEmpty()
    }

    private fun blocked(action: AuthAction): Boolean {
        val state = mutable.value
        return state.busy || state.cooldowns[action]?.isAfter(clock.instant()) == true
    }

    private fun cooldown(action: AuthAction) = action to clock.instant().plus(RESEND_DELAY)

    /**
     * Runs one server call. The returned change applies only while this attempt is current, so a reset (sign-in
     * success, sign-out, account change) drops late results. Rate limits and unavailability hold the action until the
     * server's Retry-After time.
     */
    private fun submit(
        action: AuthAction,
        onFailure: (Exception) -> Unit = {},
        block: suspend () -> (AuthUiState.() -> AuthUiState),
    ) {
        val ticket = ++attempt
        mutable.update { it.copy(busy = true, error = null, unverified = false, notice = null, fieldErrors = emptyMap()) }
        viewModelScope.launch {
            val outcome =
                try {
                    Result.success(block())
                } catch (failure: GarageFailure) {
                    Result.failure(failure)
                } catch (failure: StorageFailure) {
                    Result.failure(failure)
                }
            if (ticket == attempt) {
                outcome
                    .onSuccess { change -> mutable.update { it.change().copy(busy = false) } }
                    .onFailure { failure -> fail(action, failure as Exception, onFailure) }
            }
            // Success may have reset this model for the new session (ticket stale); a waiting link still opens.
            openArrived()
        }
    }

    private fun openArrived() {
        val token = arrived ?: return
        if (mutable.value.busy) return
        arrived = null
        receive(token)
    }

    private fun fail(
        action: AuthAction,
        failure: Exception,
        onFailure: (Exception) -> Unit,
    ) {
        val api = failure as? ApiFailure
        val until = api?.takeIf { it.status in THROTTLED }?.let { it.retryAt ?: clock.instant().plus(DEFAULT_COOLDOWN) }
        mutable.update { state ->
            state.copy(
                busy = false,
                error = AuthRules.failure(failure),
                cooldowns = if (until == null) state.cooldowns else state.cooldowns + (action to until),
            )
        }
        onFailure(failure)
    }

    private companion object {
        const val SETTLED = "invitation.settled"
        const val EMAIL_NOT_VERIFIED = "Auth.EmailNotVerified"
        const val INVALID_CODE = "Auth.InvalidVerificationCode"
        const val SIGN_IN_REQUIRED = "Invitation.SignInRequired"
        const val EMAIL_MISMATCH = "Invitation.EmailMismatch"
        const val INVALID_OR_EXPIRED = "Invitation.InvalidOrExpired"
        val THROTTLED = setOf(429, 503)
        val RESEND_DELAY: Duration = Duration.ofSeconds(60)
        val DEFAULT_COOLDOWN: Duration = Duration.ofSeconds(30)
    }
}
