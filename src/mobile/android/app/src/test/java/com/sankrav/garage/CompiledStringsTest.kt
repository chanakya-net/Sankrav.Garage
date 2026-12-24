package com.sankrav.garage

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Locale

internal class CompiledStringsTest {
    private val arguments =
        mapOf(
            "jobs_ageing" to listOf("ARG1"),
            "jobs_due_on" to listOf("ARG1"),
            "work_estimate_waiting" to listOf("ARG1", "ARG2"),
            "documents_version_badge" to listOf("ARG1"),
            "alerts_kind_approval_answered" to listOf("ARG1", "ARG2", "ARG3"),
            "sign_out_unconfirmed_jobs" to listOf("ARG1"),
            "sign_out_queue_summary" to listOf("ARG1", "ARG2", "ARG3", "ARG4", "ARG5"),
            "intake_vehicle_moved" to listOf("ARG1", "ARG2"),
            "intake_messages_consent" to listOf("ARG1"),
        )

    private fun compiled(
        directory: String,
        key: String,
    ): String {
        val id = R.string::class.java.getField(key).getInt(null)
        return TestStrings.raw(id, directory)
    }

    @Test
    fun everyParameterisedStringUsesEachIndexedArgumentOnceInAllNineLanguages() {
        for (directory in TestStrings.directories) {
            for ((key, args) in arguments) {
                val text = compiled(directory, key)
                assertFalse("$directory $key", text.contains("{{") || text.contains("}}"))
                val rendered = String.format(Locale.ROOT, text, *args.toTypedArray())
                for (arg in args) {
                    assertEquals("$directory $key $arg", 1, rendered.split(arg).size - 1)
                }
            }
        }
    }

    @Test
    fun englishValuesRenderLikeTheWeb() {
        fun render(
            key: String,
            vararg args: String,
        ): String = String.format(Locale.ROOT, compiled("values", key), *args)
        assertEquals("Open 12 days", render("jobs_ageing", "12"))
        assertEquals("Due 17 Dec 2026", render("jobs_due_on", "17 Dec 2026"))
        assertEquals("Estimate v3: 2 items need approval", render("work_estimate_waiting", "3", "2"))
        assertEquals("v3", render("documents_version_badge", "3"))
        assertEquals(
            "Customer answered estimate v3: 4 approved, 0 declined",
            render("alerts_kind_approval_answered", "3", "4", "0"),
        )
    }

    @Test
    fun reorderedAlertPlacesEveryArgumentInAllNineLanguages() {
        // Arguments always arrive in the English order (version, approved, declined). The eight Indian translations
        // put the counts before the estimate, so each must still land in its own slot.
        val version = "V7"
        val approved = "A4"
        val declined = "D0"
        for (directory in TestStrings.directories) {
            val text = compiled(directory, "alerts_kind_approval_answered")
            val slots = Regex("%(\\d)[$]s").findAll(text).map { it.groupValues[1] }.toList()
            val rendered = String.format(Locale.ROOT, text, version, approved, declined)
            for (arg in listOf(version, approved, declined)) assertEquals("$directory $arg", 1, rendered.split(arg).size - 1)
            assertTrue("$directory keeps the version after its v", rendered.contains("v$version"))
            assertTrue("$directory approved before declined", rendered.indexOf(approved) < rendered.indexOf(declined))
            if (directory == "values") {
                assertEquals(listOf("1", "2", "3"), slots)
                assertEquals("Customer answered estimate vV7: A4 approved, D0 declined", rendered)
            } else {
                assertEquals("$directory is genuinely reordered", listOf("2", "3", "1"), slots)
                assertTrue("$directory counts lead the estimate", rendered.indexOf(declined) < rendered.indexOf(version))
            }
        }
        assertEquals(
            "ग्राहक ने A4 मंज़ूर और D0 नामंज़ूर करके एस्टिमेट vV7 का जवाब दिया",
            String.format(Locale.ROOT, compiled("values-hi-rIN", "alerts_kind_approval_answered"), version, approved, declined),
        )
    }
}
