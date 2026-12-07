// Top-level build file where you can add configuration options common to all sub-projects/modules.
plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.kotlin.serialization) apply false
    alias(libs.plugins.ksp) apply false
}

// Optional: build outside the source folder. If local.properties (per-PC, not in git) has
//   buildRoot=C\:\Users\you\AppData\Local\NotchLinkBuild
// every module builds into <buildRoot>/<module> instead of <module>/build. Used because this repo sits in OneDrive,
// which locks files in build folders while it syncs them ("Unable to delete directory" on Clean). Without the line,
// nothing changes.
val buildRoot: String? = rootProject.file("local.properties").takeIf { it.isFile }?.let { f ->
    java.util.Properties().apply { f.inputStream().use { load(it) } }.getProperty("buildRoot")?.trim()?.takeIf { it.isNotEmpty() }
}
if (buildRoot != null) {
    allprojects {
        layout.buildDirectory.set(file("$buildRoot/${if (this == rootProject) "root" else name}"))
    }
}
