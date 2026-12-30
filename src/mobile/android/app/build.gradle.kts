import com.android.build.api.variant.BuildConfigField
import java.net.URI

plugins {
    alias(libs.plugins.application)
    alias(libs.plugins.compose)
    alias(libs.plugins.serialization)
    alias(libs.plugins.ksp)
    alias(libs.plugins.room)
}

val devWebHost = providers.environmentVariable("GARAGE_HOSTNAME")
    .orElse(providers.fileContents(rootProject.layout.projectDirectory.file("dev-host.local")).asText.map { it.trim() })
    .orElse("10.0.2.2").get()
val devPhotoHost = "stsankravgaragephotos.blob.core.windows.net"

fun garageHost(environment: String): String {
    val host = providers.gradleProperty("$environment.garageHost").orElse("$environment.invalid").get()
    val uri = URI("https://$host/api/")
    require(uri.host == host && uri.rawUserInfo == null) { "Invalid $environment.garageHost. Use the DNS name only." }
    return host
}

// FCM is configured per environment through Gradle properties, never a checked-in google-services.json. Without all
// four values the build compiles push out: no token is requested and alerts fall back to foreground polling.
fun pushConfig(flavor: com.android.build.api.dsl.ProductFlavor) {
    val keys = listOf("appId", "apiKey", "projectId", "senderId")
    val values = keys.map { providers.gradleProperty("${flavor.name}.firebase.$it").orElse("").get() }
    val configured = values.all { it.isNotEmpty() }
    require(configured || values.all { it.isEmpty() }) { "Set all of ${flavor.name}.firebase.{appId,apiKey,projectId,senderId} or none." }
    require(values.all { it.matches(Regex("[A-Za-z0-9:_-]*")) }) { "Invalid ${flavor.name}.firebase value" }
    flavor.buildConfigField("boolean", "PUSH_CONFIGURED", configured.toString())
    keys.zip(values).forEach { (key, value) -> flavor.buildConfigField("String", "FIREBASE_" + key.uppercase(), "\"$value\"") }
}

fun endpoint(environment: String): String = "\"https://${garageHost(environment)}/api/\""

// Account return App Links verify only for the configured HTTPS host; unconfigured builds keep a reserved .invalid host.
fun trustedHosts(
    flavor: com.android.build.api.dsl.ProductFlavor,
    host: String,
    localOrigin: String,
) {
    val photoPort = if (flavor.name == "development") providers.gradleProperty("development.photoPort").orElse("10010").get().toInt() else 0
    require(photoPort in 0..65535 && (photoPort != 0 || flavor.name != "development"))
    flavor.buildConfigField("int", "EMULATOR_PHOTO_PORT", photoPort.toString())
    val defaultPhotos = if (flavor.name == "development" && localOrigin.isEmpty()) devPhotoHost else ""
    val photoHost = providers.gradleProperty("${flavor.name}.photoHost").orElse(defaultPhotos).get()
    require(photoHost.isEmpty() || URI("https://$photoHost/").host == photoHost) { "Invalid ${flavor.name}.photoHost" }
    flavor.buildConfigField("String", "PHOTO_HOST", "\"$photoHost\"")
    flavor.manifestPlaceholders["garageHost"] = host
    flavor.buildConfigField("String", "GARAGE_HOST", "\"$host\"")
}

// Unsigned APK checks use reserved endpoints. Distribution bundles and injected
// signing must be bound to the independently approved environment.
for (environment in listOf("staging", "production")) {
    val variant = environment.replaceFirstChar { it.uppercaseChar() } + "Release"
    val signed = providers.gradleProperty("android.injected.signing.store.file").isPresent
    val configured = providers.gradleProperty("$environment.garageHost")
    val approved = providers.environmentVariable(environment.uppercase() + "_APPROVED_GARAGE_HOST")
    val validate = tasks.register("validate${variant}Distribution") {
        inputs.property("configured", configured.orElse(""))
        inputs.property("approved", approved.orElse(""))
        doLast {
            val host = configured.orNull.orEmpty()
            val suffix = host.substringAfterLast('.')
            require(
                host == approved.orNull && host.contains('.') && suffix.matches(Regex("[a-z]{2,63}")) &&
                    suffix !in setOf("invalid", "test", "example", "local", "localhost"),
            ) { "Distribution requires an approved $environment garage host." }
        }
    }
    tasks.configureEach {
        if (name == "bundle$variant" || name == "package${variant}Bundle" || (signed && name == "package$variant")) {
            dependsOn(validate)
        }
    }
}

android {
    namespace = "com.sankrav.garage"
    compileSdk {
        version = release(37) { minorApiLevel = 2 }
    }
    buildToolsVersion = "37.0.0"

    defaultConfig {
        applicationId = "com.sankrav.garage"
        minSdk = 33
        targetSdk = 37
        versionCode = 1
        versionName = "0.1.0"
        manifestPlaceholders["appLabel"] = "@string/app_name"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    flavorDimensions += "environment"
    productFlavors {
        create("development") {
            dimension = "environment"
            val host = providers.gradleProperty("development.garageHost").orElse(devWebHost).get()
            if (host in setOf("10.0.2.2", "127.0.0.1")) {
                applicationIdSuffix = ".dev"
                val port = providers.gradleProperty("development.garagePort").orElse("8080").get().toInt()
                require(port in 1..65535) { "Invalid development.garagePort" }
                buildConfigField("String", "GARAGE_API", "\"http://$host:$port/api/\"")
                trustedHosts(this, "development.invalid", "http://localhost:4100")
            } else {
                // Keep cloud sessions and offline evidence separate from the local Docker install.
                // A trial build sits beside the installed Dev app, which may be signed with another key.
                val trial = providers.gradleProperty("development.trial").orElse("false").get().toBooleanStrict()
                applicationIdSuffix = if (trial) ".dev.cloud.trial" else ".dev.cloud"
                if (trial) manifestPlaceholders["appLabel"] = "Garage Trial"
                require(host.matches(Regex("garage([.][a-z0-9-]+)+[.][a-z]{2,63}"))) {
                    "The Garage host must start with garage., such as garage.sankrav.com. Check GARAGE_HOSTNAME and dev-host.local."
                }
                require(URI("https://$host/").host == host)
                buildConfigField("String", "GARAGE_API", "\"https://$host/api/\"")
                trustedHosts(this, host, "")
            }
            pushConfig(this)
        }
        create("staging") {
            dimension = "environment"
            applicationIdSuffix = ".staging"
            buildConfigField("String", "GARAGE_API", endpoint(name))
            trustedHosts(this, garageHost(name), "")
            pushConfig(this)
        }
        create("production") {
            dimension = "environment"
            buildConfigField("String", "GARAGE_API", endpoint(name))
            trustedHosts(this, garageHost(name), "")
            pushConfig(this)
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
        }
        // The benchmark measures optimized code. The profile variant retains names for ART rule generation.
        for (type in listOf("benchmark", "profile")) {
            create(type) {
                initWith(getByName("release"))
                applicationIdSuffix = ".$type"
                signingConfig = signingConfigs.getByName("debug")
                matchingFallbacks += "release"
                isProfileable = true
                isMinifyEnabled = type == "benchmark"
                isShrinkResources = type == "benchmark"
            }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }
    lint {
        lintConfig = file("lint.xml")
        abortOnError = true
        checkReleaseBuilds = true
        checkTestSources = true
        warningsAsErrors = true
    }
    // Everything in the models folder is packaged, so it must hold model files only.
    sourceSets["main"].assets.directories += rootDir.resolve("../../../models").path
    sourceSets["main"].baselineProfiles.directories += "src/main/generated/baselineProfiles"
    sourceSets["test"].resources.directories += rootDir.resolve("../../contracts").path
    sourceSets["androidTest"].assets.directories += "$projectDir/schemas"
}

// Opt-in local visual review: skips FLAG_SECURE only in developmentDebug. Every other variant is compiled with false.
val allowScreenshots = providers.gradleProperty("development.allowScreenshots").orElse("false").get().toBooleanStrict()

androidComponents.onVariants { variant ->
    val allowed = allowScreenshots && variant.flavorName == "development" && variant.buildType == "debug"
    variant.buildConfigFields?.put("ALLOW_SCREENSHOTS", BuildConfigField("boolean", allowed.toString(), "Local review only"))
}

androidComponents.beforeVariants { variant ->
    if (variant.buildType in setOf("benchmark", "profile") && variant.flavorName != "development") {
        variant.enable = false
    }
}

// Checked-in schemas let future versions verify migrations against every released database shape.
room {
    schemaDirectory("$projectDir/schemas")
}

kotlin.compilerOptions {
    allWarningsAsErrors = true
}

dependencyLocking {
    lockAllConfigurations()
}

val ktlintTool = configurations.create("ktlintTool")
val detektTool = configurations.create("detektTool")

dependencies {
    implementation(libs.activity)
    implementation(libs.browser)
    implementation(libs.work.runtime)
    implementation(libs.camera.camera2)
    implementation(libs.camera.lifecycle)
    implementation(libs.camera.compose)
    implementation(libs.exif)
    implementation(libs.litert)
    implementation(libs.litert.gpu)
    implementation(libs.coil.compose)
    implementation(libs.coil.network)
    implementation(libs.core)
    implementation(libs.viewmodel)
    implementation(libs.lifecycle)
    implementation(libs.window)
    implementation(libs.profile)
    implementation(libs.coroutines)
    implementation(libs.json)
    implementation(libs.retrofit)
    implementation(libs.okhttp)
    implementation(libs.firebase.messaging)
    implementation(libs.room.runtime)
    ksp(libs.room.compiler)
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.material)
    implementation(libs.compose.adaptive)
    implementation(libs.compose.preview)
    debugImplementation(libs.compose.tooling)
    debugImplementation(libs.compose.test.manifest)

    testImplementation(libs.junit)
    testImplementation(libs.coroutines.test)
    testImplementation(libs.mockwebserver)
    androidTestImplementation(platform(libs.compose.bom))
    androidTestImplementation(libs.compose.test)
    androidTestImplementation(libs.android.junit)
    androidTestImplementation(libs.android.runner)
    androidTestImplementation(libs.room.testing)
    androidTestImplementation(libs.coroutines.test)
    ktlintTool(libs.ktlint)
    detektTool(libs.detekt)
}

val generatedSources =
    listOf("theme/WebTokens.kt").map {
        "main/java/com/sankrav/garage/$it"
    }
val handwritten =
    fileTree("src") {
        include("**/*.kt")
        exclude(generatedSources)
    } + rootProject.fileTree("benchmark/src") { include("**/*.kt") }

tasks.register<JavaExec>("ktlint") {
    group = "verification"
    classpath = ktlintTool
    mainClass = "com.pinterest.ktlint.Main"
    if (providers.gradleProperty("formatKotlin").isPresent) {
        args("--format")
    }
    workingDir = rootDir
    args("--reporter=plain", "--reporter=checkstyle,output=app/build/reports/ktlint.xml", "app/src/**/*.kt", "benchmark/src/**/*.kt")
    args(generatedSources.map { "!app/src/$it" })
    doFirst {
        check(!handwritten.isEmpty) { "No Kotlin sources for ktlint" }
    }
}

tasks.register<JavaExec>("detekt") {
    group = "verification"
    classpath = detektTool
    mainClass = "io.gitlab.arturbosch.detekt.cli.Main"
    args(
        "--config",
        "../detekt.yml",
        "--input",
        handwritten.files.joinToString(",") { it.absolutePath },
        "--report",
        "xml:build/reports/detekt.xml",
        "--report",
        "txt:build/reports/detekt.txt",
    )
    doFirst {
        check(!handwritten.isEmpty) { "No Kotlin sources for detekt" }
    }
}

tasks.named("check") {
    dependsOn("ktlint", "detekt")
}
