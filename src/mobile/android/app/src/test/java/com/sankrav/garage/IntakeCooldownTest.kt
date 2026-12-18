package com.sankrav.garage

import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.SubmitState
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

/** A server cooldown (Retry-After) blocks Open job in the model, not only the button, on first attempts and retries. */
internal class IntakeCooldownTest {
    private fun IntakeFixture.picked(): IntakeModel {
        val model = model()
        onMain { model.start(workspace) }
        model.await { !it.loading }
        pickRavi(model)
        onMain { model.enterEstimate() }
        return model
    }

    private fun IntakeFixture.rateLimited(seconds: Int) {
        overrides["POST /api/jobs"] = {
            json(429, """{"status":429,"code":"RateLimit.Exceeded"}""").newBuilder().addHeader("Retry-After", seconds.toString()).build()
        }
    }

    @Test
    fun firstAttemptWaitsForRetryAfter() =
        IntakeFixture().use { fixture ->
            val model = fixture.picked()
            fixture.rateLimited(30)
            fixture.onMain { model.submit() }
            val failed = model.await { it.submit is SubmitState.Failed }
            assertFalse(failed.canSubmit)
            assertTrue(failed.retryAt!!.isAfter(Instant.now().plusSeconds(20)))
            fixture.onMain { model.submit() }
            Thread.sleep(200)
            assertEquals(1, fixture.count("POST /api/jobs"))
        }

    @Test
    fun uncertainRetryWaitsForRetryAfterThenSendsTheSameRequest() =
        IntakeFixture().use { fixture ->
            val model = fixture.picked()
            fixture.dropNextJobReply.set(true)
            fixture.onMain { model.submit() }
            model.await { it.submit == SubmitState.Uncertain }
            fixture.rateLimited(1)
            fixture.onMain { model.submit() }
            model.await { it.submit == SubmitState.Uncertain && !it.canSubmit }
            fixture.onMain { model.submit() }
            Thread.sleep(200)
            assertEquals(2, fixture.count("POST /api/jobs"))
            fixture.overrides.clear()
            model.await { it.canSubmit }
            fixture.onMain { model.submit() }
            model.await { it.finished != null }
            assertEquals(1, fixture.bodies("POST /api/jobs").distinct().size)
        }
}
