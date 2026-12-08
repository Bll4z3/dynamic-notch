import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
    alias(libs.plugins.ksp)
}

ksp {
    arg("room.generateKotlin", "true")
}

// Release signing (scripts/make-apk.ps1): phone-app/keystore.properties (not in git) names the keystore and key alias;
// the password comes from NOTCHLINK_STORE_PASSWORD (the script asks for it), so it's never written to disk. Without the
// file, release builds come out unsigned and debug builds are unaffected. scripts/make-signing-key.ps1 makes the key.
val releaseSigning: Properties? = rootProject.file("keystore.properties").takeIf { it.isFile }?.let { f ->
    Properties().apply { f.inputStream().use { load(it) } }
}

// Releases pass -PappVersion=X.Y.Z (the PC app's version): versionName X.Y.Z, versionCode X*10000 + Y*100 + Z.
val appVersion: String? = (findProperty("appVersion") as String?)?.trim()?.takeIf { Regex("""\d+\.\d{1,2}\.\d{1,2}""").matches(it) }

android {
    namespace = "com.bll4z3.notchlink"
    compileSdk {
        version = release(37)
    }

    defaultConfig {
        applicationId = "com.bll4z3.notchlink"
        minSdk = 26
        targetSdk = 37
        versionCode = appVersion?.split('.')?.map(String::toInt)?.let { (a, b, c) -> a * 10000 + b * 100 + c } ?: 1
        versionName = appVersion ?: "1.0"

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    signingConfigs {
        if (releaseSigning != null) create("release") {
            storeFile = file(releaseSigning.getProperty("storeFile"))
            keyAlias = releaseSigning.getProperty("keyAlias")
            storePassword = System.getenv("NOTCHLINK_STORE_PASSWORD")
            keyPassword = System.getenv("NOTCHLINK_KEY_PASSWORD") ?: System.getenv("NOTCHLINK_STORE_PASSWORD")
        }
    }

    buildTypes {
        release {
            signingConfig = signingConfigs.findByName("release")
            optimization {
                enable = true
                packageScope = setOf("androidx.**", "kotlin.**", "kotlinx.**")
            }
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_11
        targetCompatibility = JavaVersion.VERSION_11
    }
    buildFeatures {
        compose = true
        buildConfig = true // BuildConfig.DEBUG shows the "paste pairing link" box (for the emulator, which can't scan)
    }
}

dependencies {
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.okhttp)
    implementation(libs.kotlinx.serialization.json)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.androidx.datastore.preferences) // pairing record, encrypted with an Android Keystore key (link/SecureStore.kt)
    implementation(libs.play.services.code.scanner) // Google code scanner: QR pairing without the camera permission
    implementation(libs.androidx.room.runtime) // chat history, offline queue and seen ids (data/ChatDatabase.kt)
    implementation(libs.androidx.room.ktx)
    implementation(libs.androidx.room.paging)
    ksp(libs.androidx.room.compiler)
    implementation(libs.androidx.paging.runtime)
    implementation(libs.androidx.paging.compose) // scroll-back in the chat thread
    testImplementation(libs.junit)
    androidTestImplementation(platform(libs.androidx.compose.bom))
    androidTestImplementation(libs.androidx.compose.ui.test.junit4)
    androidTestImplementation(libs.androidx.espresso.core)
    androidTestImplementation(libs.androidx.junit)
    debugImplementation(libs.androidx.compose.ui.test.manifest)
    debugImplementation(libs.androidx.compose.ui.tooling)
}