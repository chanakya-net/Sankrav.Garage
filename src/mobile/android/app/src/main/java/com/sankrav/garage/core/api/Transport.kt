package com.sankrav.garage.core.api

import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody
import okhttp3.ResponseBody
import okio.BufferedSink
import retrofit2.Call
import retrofit2.Response
import retrofit2.http.Body
import retrofit2.http.DELETE
import retrofit2.http.GET
import retrofit2.http.HTTP
import retrofit2.http.Header
import retrofit2.http.PATCH
import retrofit2.http.POST
import retrofit2.http.PUT
import retrofit2.http.QueryMap
import retrofit2.http.Streaming
import retrofit2.http.Url

/** A request body. Later stages add multipart evidence alongside JSON; every body must stay one-shot. */
internal sealed interface ApiBody {
    fun toRequestBody(): RequestBody
}

internal class JsonBody(
    val text: String,
) : ApiBody {
    override fun toRequestBody(): RequestBody = OneShot(text, JSON)

    private companion object {
        val JSON = "application/json; charset=utf-8".toMediaType()
    }
}

// Commands, including token rotation and idempotent writes, must never be retried by the HTTP stack.
private class OneShot(
    private val payload: String,
    private val type: okhttp3.MediaType?,
) : RequestBody() {
    override fun isOneShot() = true

    override fun contentType() = type

    override fun contentLength() = payload.encodeToByteArray().size.toLong()

    override fun writeTo(sink: BufferedSink) {
        sink.writeUtf8(payload)
    }
}

internal class EmptyBody : RequestBody() {
    override fun isOneShot() = true

    override fun contentType(): okhttp3.MediaType? = null

    override fun contentLength() = 0L

    override fun writeTo(sink: BufferedSink) = Unit
}

internal interface Routes {
    /** A binary download read straight from the socket. A plain call, so a cancelled caller can cancel it from any thread. */
    @Streaming
    @GET
    fun download(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
    ): Call<ResponseBody>

    @GET
    suspend fun get(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
    ): Response<ResponseBody>

    @POST
    suspend fun post(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
        @Body body: RequestBody,
    ): Response<ResponseBody>

    @PUT
    suspend fun put(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
        @Body body: RequestBody,
    ): Response<ResponseBody>

    @PATCH
    suspend fun patch(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
        @Body body: RequestBody,
    ): Response<ResponseBody>

    @DELETE
    suspend fun delete(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
    ): Response<ResponseBody>

    @HTTP(method = "DELETE", hasBody = true)
    suspend fun deleteWith(
        @Url path: String,
        @Header("Authorization") authorization: String?,
        @QueryMap query: Map<String, String>,
        @Body body: RequestBody,
    ): Response<ResponseBody>
}
