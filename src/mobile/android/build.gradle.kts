plugins {
    alias(libs.plugins.application) apply false
    alias(libs.plugins.android.test) apply false
    alias(libs.plugins.compose) apply false
    alias(libs.plugins.serialization) apply false
    alias(libs.plugins.ksp) apply false
    alias(libs.plugins.room) apply false
}

// Limit fixes for transitive tooling advisories to Android Lint's isolated classpath.
val lintGuava = libs.versions.lintGuava.get()
val lintCrypto = libs.versions.lintCrypto.get()
subprojects {
    configurations.matching { it.name == "androidLintTool" }.configureEach {
        resolutionStrategy.eachDependency {
            if (requested.group == "com.google.guava" && requested.name == "guava") useVersion(lintGuava)
            if (requested.group == "org.bouncycastle") useVersion(lintCrypto)
        }
    }
}
