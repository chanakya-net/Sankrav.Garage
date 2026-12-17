package com.sankrav.garage

import com.sankrav.garage.core.text.ErrorCodeResources
import com.sankrav.garage.core.text.ErrorText
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

internal class ErrorTextTest {
    @Test
    fun allowlistedCodesShowTheWebWording() {
        val cases =
            mapOf(
                "Auth.InvalidCredentials" to "Invalid email or password.",
                "Auth.EmailNotVerified" to "Verify your email address before signing in.",
                "Invitation.SignInRequired" to "An account already exists for this email. Sign in to accept this invitation.",
                "Job.RevisionConflict" to "Someone else changed this job. Compare and choose.",
                "Job.RequestKeyReused" to
                    "This job was already opened with different details. Check the job book before trying again.",
                "RateLimit.Exceeded" to "Too many attempts. Wait a moment and try again.",
                "Workshop.InvalidAddress" to "Enter the workshop address.",
            )
        for ((code, text) in cases) {
            assertEquals(code, text, TestStrings.raw(ErrorText.forCode(code)))
        }
    }

    @Test
    fun unknownOrMalformedCodesFallBackToTheGenericMessage() {
        val generic = ErrorText.forCode("Nothing.Here")
        assertEquals("Something went wrong. Please try again.", TestStrings.raw(generic))
        for (code in listOf(null, "", " ", "job.notfound", "Job.NotFound ", "Job_NotFound", "Job.NotFound.Extra", "<script>")) {
            assertEquals(code, generic, ErrorText.forCode(code))
        }
    }

    @Test
    fun serviceUnavailableIsTemporaryAndNeverSaysCredentialsAreWrong() {
        val byCode = ErrorText.forFailure("RateLimit.Unavailable", 503)
        val byStatus = ErrorText.forFailure(null, 503)
        assertEquals(byCode, byStatus)
        for (directory in TestStrings.directories) {
            assertFalse(
                directory,
                TestStrings.raw(byCode, directory) == TestStrings.raw(ErrorText.forCode("Auth.InvalidCredentials"), directory),
            )
        }
        assertEquals("Service is temporarily busy. Try again shortly.", TestStrings.raw(byCode))
    }

    @Test
    fun unreachableNetworkWinsOverAnyCodeOrStatus() {
        val id = ErrorText.forFailure("Job.NotFound", 404, networkUnreachable = true)
        assertEquals("Cannot reach the server. Check your network and try again.", TestStrings.raw(id))
        assertEquals(id, ErrorText.forFailure(null, null, networkUnreachable = true))
    }

    @Test
    fun statusFallbacksCoverResponsesWithoutAKnownCode() {
        val cases =
            mapOf(
                401 to "Your session ended. Sign in again.",
                403 to "You do not have permission for this action.",
                409 to "Someone else changed this just now. Refresh and try again.",
                429 to "Too many attempts. Wait a moment and try again.",
                400 to "Check the details and try again.",
                500 to "Something went wrong. Please try again.",
            )
        for ((status, text) in cases) {
            assertEquals(status.toString(), text, TestStrings.raw(ErrorText.forFailure("Unlisted.Code", status)))
        }
        assertEquals(ErrorText.forCode(null), ErrorText.forFailure(null, null))
    }

    @Test
    fun knownCodeBeatsTheStatus() {
        assertEquals(ErrorText.forCode("Job.Closed"), ErrorText.forFailure("Job.Closed", 409))
    }

    @Test
    fun fieldNamesGetSafeFieldMessages() {
        assertEquals("Enter a valid email address.", TestStrings.raw(ErrorText.forField("Email")))
        assertEquals("Enter the 6-digit code.", TestStrings.raw(ErrorText.forField("code")))
        assertEquals("Use at least 8 characters.", TestStrings.raw(ErrorText.forField("NewPassword")))
        assertEquals("Check this field.", TestStrings.raw(ErrorText.forField("Intake.OdometerKm")))
        assertEquals("Enter a valid email address.", TestStrings.raw(ErrorText.forField("Items[0].Email")))
        assertEquals("Check this field.", TestStrings.raw(ErrorText.forField(null)))
    }

    @Test
    fun everyAllowlistedCodeHasATranslationInAllNineLanguages() {
        assertTrue(ErrorCodeResources.byCode.size >= 40)
        for ((code, id) in ErrorCodeResources.byCode) {
            for (directory in TestStrings.directories) {
                assertTrue("$code in $directory", TestStrings.raw(id, directory).isNotBlank())
            }
        }
    }
}
