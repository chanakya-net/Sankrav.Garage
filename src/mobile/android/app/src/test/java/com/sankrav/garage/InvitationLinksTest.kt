package com.sankrav.garage

import com.sankrav.garage.features.auth.InvitationLinks
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

internal class InvitationLinksTest {
    private val token = "Ab-_" + "x".repeat(82)
    private val production = InvitationLinks("garage.example.in", "")
    private val development = InvitationLinks("development.invalid", "http://localhost:4100")

    @Test
    fun configuredHttpsLinkYieldsItsToken() {
        assertEquals(token, production.token("https://garage.example.in/accept-invitation?token=$token"))
        assertEquals(token, production.token("  https://GARAGE.example.in:443/accept-invitation?utm=mail&token=$token  "))
    }

    @Test
    fun otherHostsPathsSchemesAndDecorationsAreRejected() {
        assertNull(production.token("https://evil.example.in/accept-invitation?token=$token"))
        assertNull(production.token("https://garage.example.in/accept-invitation/?token=$token"))
        assertNull(production.token("http://garage.example.in/accept-invitation?token=$token"))
        assertNull(production.token("https://garage.example.in:8443/accept-invitation?token=$token"))
        assertNull(production.token("https://user@garage.example.in/accept-invitation?token=$token"))
        assertNull(production.token("https://garage.example.in/accept-invitation?token=$token#x"))
        assertNull(production.token("http://localhost:4100/accept-invitation?token=$token"))
    }

    @Test
    fun duplicateMissingOrMalformedTokensAreRejected() {
        assertNull(production.token("https://garage.example.in/accept-invitation?token=$token&token=$token"))
        assertNull(production.token("https://garage.example.in/accept-invitation"))
        assertNull(production.token("https://garage.example.in/accept-invitation?token=short"))
        assertNull(production.token("https://garage.example.in/accept-invitation?token=bad%20token%20value%20here%20x"))
        assertNull(production.token(""))
    }

    @Test
    fun bareTokenIsAccepted() {
        assertEquals(token, production.token(token))
        assertEquals(token, development.token(" $token\n"))
    }

    @Test
    fun developmentAcceptsTheLocalWebOriginButNeverTheReservedHost() {
        assertEquals(token, development.token("http://localhost:4100/accept-invitation?token=$token"))
        assertNull(development.token("http://localhost:4200/accept-invitation?token=$token"))
        assertNull(development.token("https://development.invalid/accept-invitation?token=$token"))
    }
}
