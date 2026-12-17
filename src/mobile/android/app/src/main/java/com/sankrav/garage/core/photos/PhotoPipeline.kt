package com.sankrav.garage.core.photos

import com.sankrav.garage.core.api.ApiFailure

internal data class JpegStep(
    val edge: Int,
    val quality: Int,
)

/** Shared size and header rules. A scan stops at SOS, before the compressed entropy data. */
internal object PhotoPipeline {
    private val ladder = listOf(JpegStep(2560, 82), JpegStep(2560, 72), JpegStep(2560, 62), JpegStep(2048, 72), JpegStep(1600, 72))
    val preview = JpegStep(480, 75)
    val maxEdge = ladder.first().edge

    fun full(encode: (JpegStep) -> ByteArray): ByteArray {
        var result = byteArrayOf()
        for (step in ladder) {
            result = encode(step)
            if (result.size <= 1_800_000) break
        }
        return checked(result, 2_097_152)
    }

    fun thumbnail(encode: (JpegStep) -> ByteArray): ByteArray {
        for (step in listOf(preview, JpegStep(480, 65), JpegStep(480, 55))) {
            val bytes = encode(step)
            if (bytes.size <= 204_800) return clean(bytes)
        }
        throw ApiFailure(400, "Photo.TooLarge")
    }

    private fun checked(
        data: ByteArray,
        limit: Int,
    ): ByteArray {
        if (data.size > limit) throw ApiFailure(400, "Photo.TooLarge")
        return clean(data)
    }

    private fun clean(data: ByteArray): ByteArray {
        if (data.size < 6 || data.byte(0) != 0xff || data.byte(1) != 0xd8) invalid()
        var offset = 2
        while (offset < data.lastIndex) {
            if (data.byte(offset++) != 0xff) invalid()
            while (offset < data.lastIndex && data.byte(offset) == 0xff) offset++
            val marker = data.byte(offset++)
            checkHeader(marker)
            if (offset >= data.lastIndex) invalid()
            val length = data.byte(offset) * 256 + data.byte(offset + 1)
            if (length < 2 || offset + length > data.size) invalid()
            if (marker == 0xda) return data
            offset += length
        }
        invalid()
    }

    private fun checkHeader(marker: Int) {
        // Stuffing, TEM, RSTn, SOI and EOI have no length field and never belong before SOS: a malformed header.
        if (marker == 0x00 || marker == 0x01 || marker in 0xd0..0xd9) invalid()
        if (marker == 0xe1 || marker == 0xed) throw ApiFailure(400, "Photo.MetadataPresent")
    }

    private fun invalid(): Nothing = throw ApiFailure(400, "Photo.InvalidFile")

    private fun ByteArray.byte(index: Int) = this[index].toInt() and 0xff
}
