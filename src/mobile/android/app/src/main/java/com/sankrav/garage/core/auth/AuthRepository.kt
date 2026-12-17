package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.AcceptInvitationRequest
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.ConfirmPasswordResetRequest
import com.sankrav.garage.core.api.EmailOnlyRequest
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.RegisterRequest
import com.sankrav.garage.core.api.SignInRequest
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.VerifyEmailRequest
import com.sankrav.garage.core.api.jsonOf
import kotlinx.serialization.json.JsonObject

/**
 * Identity endpoints. Public calls never carry a bearer and never trigger refresh. Every returned session is
 * installed through [SessionCoordinator.install], which also routes setup, selection or the active workshop.
 */
internal class AuthRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) {
    suspend fun signIn(
        email: String,
        password: String,
        remember: Boolean,
        workshopId: String? = null,
    ) {
        val body = jsonOf(SignInRequest(email.trim(), password, workshopId))
        session.install(api.send<AuthSessionResponse>(Verb.Post, "auth/sign-in", null, body).value, remember)
    }

    suspend fun register(
        displayName: String,
        email: String,
        phone: String?,
    ) {
        val body = jsonOf(RegisterRequest(displayName.trim(), email.trim(), phone?.trim()?.takeIf { it.isNotEmpty() }))
        api.send<JsonObject>(Verb.Post, "auth/register", null, body)
    }

    suspend fun verifyEmail(
        email: String,
        code: String,
        password: String,
        remember: Boolean,
    ) {
        val body = jsonOf(VerifyEmailRequest(email.trim(), code.trim(), password))
        session.install(api.send<AuthSessionResponse>(Verb.Post, "auth/verify-email", null, body).value, remember)
    }

    suspend fun resendVerification(email: String) {
        api.send<JsonObject>(Verb.Post, "auth/resend-verification", null, jsonOf(EmailOnlyRequest(email.trim())))
    }

    suspend fun requestPasswordReset(email: String) {
        api.send<JsonObject>(Verb.Post, "auth/password-reset", null, jsonOf(EmailOnlyRequest(email.trim())))
    }

    suspend fun confirmPasswordReset(
        email: String,
        code: String,
        newPassword: String,
    ) {
        val body = jsonOf(ConfirmPasswordResetRequest(email.trim(), code.trim(), newPassword))
        api.sendNoContent(Verb.Post, "auth/password-reset/confirm", null, body)
    }

    /**
     * Accepts an invitation as the signed-in person (bearer attached) or as a new account. The returned session
     * replaces the current one; a signed-in person keeps their remember preference.
     */
    suspend fun acceptInvitation(
        token: String,
        displayName: String?,
        password: String?,
        remember: Boolean,
    ) {
        val keep = if (session.state.value is SessionState.SignedOut) remember else session.remembered
        val body = jsonOf(AcceptInvitationRequest(token.trim(), displayName?.trim(), password))
        val response =
            session.optionalWrite { bearer ->
                api.send<AuthSessionResponse>(Verb.Post, "invitations/accept", bearer, body).value
            }
        session.install(response, keep)
    }
}
