package com.sankrav.garage.features.auth

import java.net.URI
import java.net.URISyntaxException
import java.net.URLDecoder
import java.nio.charset.StandardCharsets

/**
 * Validates invitation links from App Links and pasted text (SPEC 4.7). Only the configured HTTPS [host] with the
 * exact path is accepted, plus [localOrigin] (development only) for local invitation emails, and a bare token. A link
 * must carry exactly one well-formed token. Nothing here logs or keeps the token.
 */
internal class InvitationLinks(
    private val host: String,
    private val localOrigin: String,
) {
    /** The invitation token in [text], or null when it is not a valid invitation link or token. */
    fun token(text: String): String? {
        val value = text.trim()
        if (value.isEmpty() || value.length > MAX_LINK) return null
        if (TOKEN.matches(value)) return value
        val uri =
            try {
                URI(value)
            } catch (_: URISyntaxException) {
                return null
            }
        return if (allowed(uri)) single(uri.rawQuery) else null
    }

    private fun allowed(uri: URI): Boolean {
        if (uri.rawUserInfo != null || uri.rawFragment != null || uri.rawPath != PATH) return false
        val secure =
            uri.scheme.equals("https", ignoreCase = true) &&
                uri.host.equals(host, ignoreCase = true) &&
                uri.port in setOf(-1, HTTPS_PORT) &&
                !host.endsWith(RESERVED)
        return secure || local(uri)
    }

    private fun local(uri: URI): Boolean {
        if (localOrigin.isEmpty()) return false
        val origin = URI(localOrigin)
        return uri.scheme.equals(origin.scheme, ignoreCase = true) &&
            uri.host.equals(origin.host, ignoreCase = true) &&
            uri.port == origin.port
    }

    private fun single(query: String?): String? {
        val tokens =
            query
                .orEmpty()
                .split('&')
                .filter { it.substringBefore('=') == PARAMETER }
                .map { decode(it.substringAfter('=', "")) }
        return tokens.singleOrNull()?.takeIf { TOKEN.matches(it) }
    }

    private fun decode(value: String): String? =
        try {
            URLDecoder.decode(value, StandardCharsets.UTF_8)
        } catch (_: IllegalArgumentException) {
            null
        }

    private companion object {
        const val PATH = "/accept-invitation"
        const val PARAMETER = "token"
        const val RESERVED = ".invalid"
        const val HTTPS_PORT = 443
        const val MAX_LINK = 2048

        /** Base64url without padding, as issued by the Garage API for 16 to 128 random bytes. */
        val TOKEN = Regex("[A-Za-z0-9_-]{22,171}")
    }
}
