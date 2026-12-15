import org.gradle.api.tasks.testing.Test

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
}

android {
    namespace = "app.cwcopilot.mobile"
    compileSdk = 36

    defaultConfig {
        applicationId = "app.cwcopilot.mobile"
        minSdk = 23
        targetSdk = 36
        versionCode = 3
        versionName = "1.0.0-rc.6"

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
            val keyPath = providers.environmentVariable("CWCOPILOT_ANDROID_KEYSTORE").orNull
            val keyPassword = providers.environmentVariable("CWCOPILOT_ANDROID_KEY_PASSWORD").orNull
            if (keyPath != null || keyPassword != null) {
                require(!keyPath.isNullOrBlank() && !keyPassword.isNullOrBlank()) { "Both local Android signing values are required." }
                signingConfig = signingConfigs.create("localRelease") {
                    storeFile = file(keyPath)
                    storePassword = keyPassword
                    keyAlias = "cwcopilot-release"
                    this.keyPassword = keyPassword
                }
            }
        }
    }

    buildFeatures {
        compose = true
        buildConfig = false
    }

    testOptions {
        unitTests.isIncludeAndroidResources = true
        unitTests.isReturnDefaultValues = true
    }

    sourceSets {
        getByName("test").resources.directories.add(
            "../../contracts/fixtures/agent-v1",
        )
    }
}

dependencies {
    val composeBom = platform(libs.androidx.compose.bom)

    implementation(composeBom)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.kotlinx.serialization.json)
    implementation(libs.androidx.datastore.preferences)
    implementation(libs.okhttp)
    implementation(libs.okhttp.sse)

    debugImplementation(libs.androidx.compose.ui.tooling)

    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.kotlinx.serialization.json)
    testImplementation(libs.okhttp.mockwebserver)
}

tasks.withType<Test>().configureEach {
    providers.gradleProperty("trainingOrigin").orNull?.let { origin ->
        systemProperty("cwcopilot.training.origin", origin)
    }
    providers.gradleProperty("simulatorOrigin").orNull?.let { origin ->
        systemProperty("cwcopilot.simulator.origin", origin)
    }
}
