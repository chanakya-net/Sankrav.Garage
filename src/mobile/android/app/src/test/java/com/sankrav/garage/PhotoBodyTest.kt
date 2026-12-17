package com.sankrav.garage

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.Deadline
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.PhotoBody
import com.sankrav.garage.core.api.Verb
import kotlinx.coroutines.test.runTest
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

internal class PhotoBodyTest {
    @get:Rule
    val folder = TemporaryFolder()

    @Test
    fun streamsOneShotPutWithNoPrivatePaths() =
        runTest {
            val photo = folder.newFile("private-original.jpg").apply { writeText("full image") }
            val preview = folder.newFile("private-thumb.jpg").apply { writeText("thumbnail") }
            val fields = mapOf("kind" to "Damage", "locationSource" to "None", "sha256" to "digest")
            val body = PhotoBody(photo, preview, fields)
            assertTrue(body.toRequestBody().isOneShot())
            MockWebServer().use { server ->
                server.start()
                server.enqueue(
                    MockResponse
                        .Builder()
                        .code(201)
                        .body("{}")
                        .build(),
                )
                val api = GarageApi(server.url("/api/").toString(), "Garage")
                val result = api.exchange(ApiCall(Verb.Put, "jobs/a/photos/b", "token", body, deadline = Deadline.Upload))
                assertEquals(201, result.status)
                val request = server.takeRequest()
                assertEquals("PUT", request.method)
                assertEquals("/api/jobs/a/photos/b", request.url.encodedPath)
                val content = requireNotNull(request.body).utf8()
                assertFalse(content.contains("private-"))
                assertTrue(content.contains("name=\"photo\"; filename=\"photo.jpg\""))
                assertTrue(content.contains("name=\"preview\"; filename=\"preview.jpg\""))
                assertTrue(content.contains("full image"))
                assertTrue(content.contains("thumbnail"))
                fields.forEach { (key, value) ->
                    assertTrue(content.contains("name=\"$key\""))
                    assertTrue(content.contains("\r\n\r\n$value\r\n"))
                }
                assertFalse(content.contains("latitude"))
            }
        }
}
