package com.sankrav.garage.core.storage

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.GeneralSecurityException
import java.security.KeyStore
import java.security.ProviderException
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Seals private records at rest. Associated data binds each value to its owner so rows cannot be swapped. */
internal interface PayloadCipher {
    fun seal(
        plain: ByteArray,
        associated: ByteArray,
    ): ByteArray

    fun open(
        sealed: ByteArray,
        associated: ByteArray,
    ): ByteArray
}

/** AES-256-GCM with a non-exportable Android Keystore key. Failures surface as [StorageFailure]. */
internal class KeystoreAead(
    private val alias: String,
) : PayloadCipher {
    override fun seal(
        plain: ByteArray,
        associated: ByteArray,
    ): ByteArray =
        guarded {
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.ENCRYPT_MODE, key())
            cipher.updateAAD(associated)
            cipher.iv + cipher.doFinal(plain)
        }

    override fun open(
        sealed: ByteArray,
        associated: ByteArray,
    ): ByteArray =
        guarded {
            if (sealed.size < IV_BYTES + TAG_BITS / Byte.SIZE_BITS) throw StorageFailure()
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(TAG_BITS, sealed, 0, IV_BYTES))
            cipher.updateAAD(associated)
            cipher.doFinal(sealed, IV_BYTES, sealed.size - IV_BYTES)
        }

    private fun <T> guarded(action: () -> T): T =
        try {
            action()
        } catch (_: GeneralSecurityException) {
            throw StorageFailure()
        } catch (_: ProviderException) {
            throw StorageFailure()
        }

    private fun key(): SecretKey {
        val store = KeyStore.getInstance(KEYSTORE).apply { load(null) }
        val existing = store.getKey(alias, null)
        if (existing is SecretKey) return existing
        val spec =
            KeyGenParameterSpec
                .Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setKeySize(KEY_BITS)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build()
        return KeyGenerator
            .getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE)
            .apply { init(spec) }
            .generateKey()
    }

    private companion object {
        const val IV_BYTES = 12
        const val TAG_BITS = 128
        const val KEY_BITS = 256
        const val KEYSTORE = "AndroidKeyStore"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
    }
}
