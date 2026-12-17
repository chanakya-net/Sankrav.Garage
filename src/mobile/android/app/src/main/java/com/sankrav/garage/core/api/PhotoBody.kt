package com.sankrav.garage.core.api

import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.asRequestBody
import okio.BufferedSink
import java.io.File

/** Stream the two frozen files. Only a new outbox claim may send another copy after a lost response. */
internal class PhotoBody(
    private val photo: File,
    private val preview: File,
    private val fields: Map<String, String>,
) : ApiBody {
    override fun toRequestBody(): RequestBody {
        val jpeg = "image/jpeg".toMediaType()
        val builder =
            MultipartBody
                .Builder()
                .setType(MultipartBody.FORM)
                .addFormDataPart("photo", "photo.jpg", photo.asRequestBody(jpeg))
                .addFormDataPart("preview", "preview.jpg", preview.asRequestBody(jpeg))
        fields.forEach { (name, value) -> builder.addFormDataPart(name, value) }
        val body = builder.build()
        return object : RequestBody() {
            override fun isOneShot() = true

            override fun contentType() = body.contentType()

            override fun contentLength() = body.contentLength()

            override fun writeTo(sink: BufferedSink) = body.writeTo(sink)
        }
    }
}
