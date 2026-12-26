package com.sankrav.garage.core.photos

import android.content.Context
import coil3.ImageLoader
import coil3.network.okhttp.OkHttpNetworkFetcherFactory
import coil3.request.CachePolicy
import com.sankrav.garage.BuildConfig
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import java.io.IOException
import java.time.Duration

/** Never pass an unchecked URL to Coil. This also rejects local files, resources and content URIs. */
internal fun imageUrl(
    source: String,
    host: String = BuildConfig.PHOTO_HOST,
    api: String = BuildConfig.GARAGE_API,
): String? {
    val url = source.toHttpUrlOrNull() ?: return null
    if (url.username.isNotEmpty() || url.password.isNotEmpty() || url.fragment != null || url.queryParameter("sig").isNullOrBlank()) {
        return null
    }
    // OkHttp lowercases hosts. A configured name may not be, and DNS names are case-insensitive.
    if (url.isHttps && url.port == 443 && url.host.equals(host, ignoreCase = true)) return url.toString()

    return developmentUrl(url, api)
}

private fun developmentUrl(
    url: okhttp3.HttpUrl,
    api: String,
): String? {
    if (BuildConfig.EMULATOR_PHOTO_PORT <= 0) return null
    // Only the development flavor can reach Azurite through the emulator bridge or adb reverse.
    val apiUrl = api.toHttpUrlOrNull() ?: return null
    val bridgeHost =
        when {
            !apiUrl.isHttps && apiUrl.host in setOf("10.0.2.2", "127.0.0.1") -> apiUrl.host
            apiUrl.isHttps && apiUrl.host.endsWith(".sankrav.test") -> "127.0.0.1"
            else -> return null
        }
    val emulator = url.host in setOf("localhost", "127.0.0.1", bridgeHost) && url.port == BuildConfig.EMULATOR_PHOTO_PORT
    if (!emulator || url.isHttps || !url.encodedPath.startsWith("/devstoreaccount1/")) return null
    return url
        .newBuilder()
        .host(bridgeHost)
        .build()
        .toString()
}

internal fun privateImageLoader(context: Context): ImageLoader {
    val client =
        OkHttpClient
            .Builder()
            .followRedirects(false)
            .followSslRedirects(false)
            .retryOnConnectionFailure(false)
            .callTimeout(Duration.ofSeconds(28))
            .addInterceptor { chain ->
                val request = chain.request()
                if (imageUrl(request.url.toString()) == null || request.header("Authorization") != null) {
                    throw IOException("Invalid storage origin")
                }
                chain.proceed(request)
            }.build()
    return ImageLoader
        .Builder(context)
        .components { add(OkHttpNetworkFetcherFactory(callFactory = { client })) }
        .diskCache(null)
        .diskCachePolicy(CachePolicy.DISABLED)
        .memoryCache(null)
        .memoryCachePolicy(CachePolicy.DISABLED)
        .build()
}
