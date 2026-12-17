package com.sankrav.garage

import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.storage.AndroidSecretStore
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

internal class SecureStorageTest {
    @Test
    fun roundTripsAndDeletesEncryptedSecret() =
        runTest {
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val store = AndroidSecretStore(context)
            val key = "test-session-token"
            store.write(key, "")
            assertNull(store.read(key))
            store.write(key, "sample-value")
            assertEquals("sample-value", store.read(key))
            store.write(key, "")
            assertNull(store.read(key))
        }
}
