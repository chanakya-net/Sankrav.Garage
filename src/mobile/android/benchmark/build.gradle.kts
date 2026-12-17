plugins {
    alias(libs.plugins.android.test)
}

android {
    namespace = "com.sankrav.garage.benchmark"
    targetProjectPath = ":app"
    compileSdk {
        version = release(37) { minorApiLevel = 2 }
    }
    buildToolsVersion = "37.0.0"
    defaultConfig {
        minSdk = 33
        targetSdk = 37
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        missingDimensionStrategy("environment", "development")
    }
    buildTypes {
        for (type in listOf("benchmark", "profile")) {
            create(type) {
                isDebuggable = true
                signingConfig = signingConfigs.getByName("debug")
                matchingFallbacks += "release"
            }
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }
    experimentalProperties["android.experimental.self-instrumenting"] = true
}

androidComponents.beforeVariants { variant ->
    variant.enable = variant.buildType in setOf("benchmark", "profile")
}

kotlin.compilerOptions {
    allWarningsAsErrors = true
}

dependencyLocking {
    lockAllConfigurations()
}

// Patch the transitive trace parser within its compatible major. The app never uses Wire.
val traceRuntime = libs.versions.benchmarkWire.get()
configurations.configureEach {
    resolutionStrategy.eachDependency {
        if (requested.group == "com.squareup.wire" && requested.name in setOf("wire-runtime", "wire-runtime-jvm")) {
            useVersion(traceRuntime)
        }
    }
}

dependencies {
    implementation(libs.macrobenchmark)
    implementation(libs.uiautomator)
    implementation(libs.android.junit)
    implementation(libs.android.runner)
}

// Keep refresh explicit: a normal build must never boot devices or overwrite reviewed inputs.
val captured = layout.buildDirectory.dir("outputs/connected_android_test_additional_output/profile/connected")
val profiles = rootProject.layout.projectDirectory.dir("app/src/main/generated/baselineProfiles")
tasks.register("recordGarageProfiles") {
    group = "verification"
    description = "Run the launch journeys on one connected device and refresh startup and baseline ART rules."
    dependsOn("connectedProfileAndroidTest")
    doLast {
        fun rules(fileName: String): List<String> {
            val files = captured.get().asFileTree.matching { include("**/$fileName") }.files
            check(files.size == 1) { "Expected a single $fileName; select one device with ANDROID_SERIAL." }
            val source = files.single().readLines().filter { it.isNotBlank() }
            check(source.isNotEmpty() && source.all { it.contains("Lcom/sankrav/garage/") }) { "Invalid $fileName" }
            return source
        }
        val startup = rules("LaunchProfiles_startup-startup-prof.txt")
        val preferences = rules("LaunchProfiles_preferences-baseline-prof.txt")
        val baseline = (startup + preferences).distinct().sorted()
        check(baseline.size > startup.size) { "The preferences journey emitted no additional rules" }
        profiles.asFile.mkdirs()
        profiles.file("startup-prof.txt").asFile.writeText(startup.sorted().joinToString("\n", postfix = "\n"))
        profiles.file("baseline-prof.txt").asFile.writeText(baseline.joinToString("\n", postfix = "\n"))
        logger.lifecycle("Recorded ${startup.size} startup rules and ${baseline.size} baseline rules.")
    }
}
