plugins {
    alias(libs.plugins.application) apply false
    alias(libs.plugins.android.test) apply false
    alias(libs.plugins.compose) apply false
    alias(libs.plugins.serialization) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.room) apply false
}

// The app, KSP, benchmark and lint graphs all resolve Guava through transitive dependencies.
val guava = libs.versions.guava.get()
val lintCrypto = libs.versions.lintCrypto.get()
subprojects {
    configurations.configureEach {
        val isLint = name == "androidLintTool"
        resolutionStrategy.eachDependency {
            if (requested.group == "com.google.guava" && requested.name == "guava") useVersion(guava)
            if (isLint && requested.group == "org.bouncycastle") useVersion(lintCrypto)
        }
    }
}
