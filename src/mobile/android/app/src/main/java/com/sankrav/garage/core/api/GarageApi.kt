package com.sankrav.garage.core.api

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonElement
import okhttp3.ConnectionPool
import okhttp3.OkHttpClient
import okhttp3.RequestBody
import okhttp3.ResponseBody
import retrofit2.Call
import retrofit2.Response
import retrofit2.Retrofit
import java.io.IOException
import java.io.InputStream
import java.time.Clock
import java.time.Duration
import java.time.Instant
import java.util.concurrent.TimeUnit

/** Overall deadlines per SPEC 7.1. */
internal enum class Deadline(
    val connect: Duration,
    val read: Duration,
    val write: Duration,
    val call: Duration,
) {
    Standard(Duration.ofSeconds(8), Duration.ofSeconds(18), Duration.ofSeconds(12), Duration.ofSeconds(28)),
    Document(Duration.ofSeconds(8), Duration.ofSeconds(30), Duration.ofSeconds(12), Duration.ofSeconds(40)),
    Upload(Duration.ofSeconds(8), Duration.ofSeconds(30), Duration.ofSeconds(90), Duration.ofSeconds(120)),
}

internal enum class Verb {
    Get,
    Post,
    Put,
    Patch,
    Delete,
}

/** A relative API request. [path] never starts with a slash or the api prefix; query values stay separate. */
internal class ApiCall(
    val verb: Verb,
    val path: String,
    val token: String? = null,
    val body: ApiBody? = null,
    val query: Map<String, String> = emptyMap(),
    val deadline: Deadline = Deadline.Standard,
)

/** A successful response. [body] is empty for 204. */
internal class ApiResponse(
    val status: Int,
    val body: String,
    val date: Instant? = null,
)

/** A decoded success that keeps the status where 201 (first save) and 200 (replay) differ. */
internal data class Sent<T>(
    val status: Int,
    val value: T,
) {
    val replayed: Boolean
        get() = status == HTTP_OK
}

internal const val HTTP_OK = 200
internal const val HTTP_CREATED = 201
internal const val HTTP_NO_CONTENT = 204
internal const val HTTP_UNAUTHORIZED = 401

internal class GarageApi(
    private val baseUrl: String,
    userAgent: String,
    private val clock: Clock = Clock.systemUTC(),
) {
    private val base =
        OkHttpClient
            .Builder()
            .retryOnConnectionFailure(false)
            .followRedirects(false)
            .followSslRedirects(false)
            .addInterceptor { chain ->
                chain.proceed(
                    chain
                        .request()
                        .newBuilder()
                        .header("User-Agent", userAgent)
                        .build(),
                )
            }.build()

    private val reads = routes(ConnectionPool(IDLE_CONNECTIONS, IDLE_SECONDS, TimeUnit.SECONDS))

    // A server, load balancer or mobile network may silently drop an idle connection. A command sent into one is lost
    // with an unknown outcome, and a lost token rotation signs the person out, so commands always connect afresh.
    private val commands = routes(ConnectionPool(0, 1, TimeUnit.SECONDS))

    private fun routes(pool: ConnectionPool): Map<Deadline, Routes> =
        Deadline.entries.associateWith { deadline ->
            val client =
                base
                    .newBuilder()
                    .connectionPool(pool)
                    .connectTimeout(deadline.connect)
                    .readTimeout(deadline.read)
                    .writeTimeout(deadline.write)
                    .callTimeout(deadline.call)
                    .build()
            Retrofit
                .Builder()
                .baseUrl(baseUrl)
                .client(client)
                .build()
                .create(Routes::class.java)
        }

    suspend inline fun <reified T> get(
        path: String,
        token: String?,
        query: Map<String, String> = emptyMap(),
        deadline: Deadline = Deadline.Standard,
    ): T = decode(exchange(ApiCall(Verb.Get, path, token, query = query, deadline = deadline)).body)

    /** Sends a JSON command and decodes its body. Use [Sent.status] where replay matters. */
    suspend inline fun <reified T> send(
        verb: Verb,
        path: String,
        token: String?,
        payload: JsonElement?,
        deadline: Deadline = Deadline.Standard,
    ): Sent<T> {
        val response = exchange(ApiCall(verb, path, token, payload?.let { JsonBody(it.toString()) }, deadline = deadline))
        return Sent(response.status, decode(response.body))
    }

    /** Sends a command whose only valid success is 204 No Content. */
    suspend fun sendNoContent(
        verb: Verb,
        path: String,
        token: String?,
        payload: JsonElement?,
        deadline: Deadline = Deadline.Standard,
    ) {
        val response = exchange(ApiCall(verb, path, token, payload?.let { JsonBody(it.toString()) }, deadline = deadline))
        if (response.status != HTTP_NO_CONTENT) throw ProtocolFailure()
    }

    inline fun <reified T> decode(body: String): T =
        try {
            garageJson.decodeFromString<T>(body)
        } catch (_: SerializationException) {
            throw ProtocolFailure()
        } catch (_: IllegalArgumentException) {
            throw ProtocolFailure()
        }

    /**
     * Streams a binary 200 response (a PDF) to [read] straight from the socket, never holding the body in memory.
     * [read] runs on the IO dispatcher and must consume the stream before returning. Any other status, a body of another
     * media type or a declared length over [maxBytes] fails before a byte is read. Cancelling the caller cancels the HTTP
     * call, which is thread-safe and never blocks; the body is closed only by the thread reading it.
     */
    suspend fun <T> stream(
        call: ApiCall,
        mediaType: String,
        maxBytes: Long,
        read: (InputStream) -> T,
    ): T {
        require(call.verb == Verb.Get && call.path.matches(ALLOWED_PATH) && !call.path.startsWith(API_PREFIX)) { "Invalid download" }
        val request = reads.getValue(call.deadline).download(call.path, call.token?.let { "Bearer $it" }, call.query)
        return coroutineScope {
            val reading = async(Dispatchers.IO) { receive(request, mediaType, maxBytes, read) }
            try {
                reading.await()
            } catch (cancelled: CancellationException) {
                request.cancel()
                throw cancelled
            }
        }
    }

    private fun <T> receive(
        request: Call<ResponseBody>,
        mediaType: String,
        maxBytes: Long,
        read: (InputStream) -> T,
    ): T {
        val response =
            try {
                request.execute()
            } catch (error: IOException) {
                throw downloadFailure(request, error)
            }
        if (!response.isSuccessful) throw problem(response, clock)
        val body = response.body() ?: throw ProtocolFailure()
        return body.use {
            val type = it.contentType()
            val accepted = type != null && "${type.type}/${type.subtype}" == mediaType && it.contentLength() <= maxBytes
            if (response.code() != HTTP_OK || !accepted) throw ProtocolFailure()
            try {
                read(it.byteStream())
            } catch (error: IOException) {
                throw downloadFailure(request, error)
            }
        }
    }

    /** A read broken by [Call.cancel] is the caller's cancellation, not a network fault. */
    private fun downloadFailure(
        request: Call<ResponseBody>,
        error: IOException,
    ): Exception = if (request.isCanceled) CancellationException("Download cancelled") else NetworkFailure(error)

    suspend fun exchange(call: ApiCall): ApiResponse =
        withContext(Dispatchers.IO) {
            // Never resolve a server-returned URL, even if a caller forgets to validate an ID.
            require(call.path.matches(ALLOWED_PATH) && !call.path.startsWith(API_PREFIX)) { "Invalid relative path" }
            val response =
                try {
                    dispatch(call)
                } catch (error: IOException) {
                    throw NetworkFailure(error)
                }
            if (!response.isSuccessful) throw problem(response, clock)
            val body =
                try {
                    response.body()?.use { it.string() }.orEmpty()
                } catch (error: IOException) {
                    throw NetworkFailure(error)
                }
            ApiResponse(response.code(), body, response.headers().getInstant("Date"))
        }

    private suspend fun dispatch(call: ApiCall): Response<ResponseBody> {
        val route = (if (call.verb == Verb.Get) reads else commands).getValue(call.deadline)
        val bearer = call.token?.let { "Bearer $it" }
        val body: RequestBody? = call.body?.toRequestBody()
        return when (call.verb) {
            Verb.Get -> {
                route.get(call.path, bearer, call.query)
            }

            Verb.Post -> {
                route.post(call.path, bearer, call.query, body ?: EmptyBody())
            }

            Verb.Put -> {
                route.put(call.path, bearer, call.query, body ?: EmptyBody())
            }

            Verb.Patch -> {
                route.patch(call.path, bearer, call.query, body ?: EmptyBody())
            }

            Verb.Delete -> {
                if (body == null) route.delete(call.path, bearer, call.query) else route.deleteWith(call.path, bearer, call.query, body)
            }
        }
    }

    private companion object {
        const val IDLE_CONNECTIONS = 5
        const val IDLE_SECONDS = 30L
        val ALLOWED_PATH = Regex("[A-Za-z0-9-]+(?:/[A-Za-z0-9-]+)*")

        /** The base URL already ends with /api/. A second prefix would silently address another route. */
        const val API_PREFIX = "api/"
    }
}
