plugins {
  alias(libs.plugins.android.application)
}

android {
  namespace = "com.jgsteam.parrotboost"
  compileSdk = 36

  defaultConfig {
    applicationId = "com.jgsteam.parrotboost"
    minSdk = 24
    targetSdk = 36
    versionCode = 4
    versionName = "1.0.2"

    testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    vectorDrawables.useSupportLibrary = true
  }

  androidResources {
    localeFilters += listOf("en", "pl", "nb", "no", "de", "fr", "ja", "zh-rCN")
  }

  signingConfigs {
    create("release") {
      storeFile = rootProject.file("jgs-release.jks")
      storePassword = System.getenv("PARROTBOOST_STORE_PASS") ?: "JgsParrot2026!"
      keyAlias = "jgsteam"
      keyPassword = System.getenv("PARROTBOOST_KEY_PASS") ?: "JgsParrot2026!"
    }
  }

  buildTypes {
    release {
      isMinifyEnabled = true
      isShrinkResources = true
      proguardFiles(
        getDefaultProguardFile("proguard-android-optimize.txt"),
        "proguard-rules.pro"
      )
      signingConfig = signingConfigs.getByName("release")
    }
    debug {
      isMinifyEnabled = false
      applicationIdSuffix = ".debug"
    }
  }

  compileOptions {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
  }

  buildFeatures {
    viewBinding = true
    aidl = false
    buildConfig = false
    compose = false
    shaders = false
  }

  packaging {
    resources {
      excludes += "/META-INF/{AL2.0,LGPL2.1}"
      excludes += "/META-INF/versions/**"
      excludes += "/META-INF/*.kotlin_module"
      excludes += "kotlin-tooling-metadata.json"
      excludes += "DebugProbesKt.bin"
    }
  }
}

kotlin {
  jvmToolchain(17)
}

dependencies {
  implementation(libs.androidx.core.ktx)
  implementation(libs.androidx.appcompat)
  implementation(libs.google.material)
  implementation(libs.androidx.recyclerview)
  implementation(libs.androidx.fragment.ktx)
  implementation(libs.androidx.lifecycle.runtime.ktx)
  implementation(libs.kotlinx.coroutines.android)

  testImplementation(libs.junit)
  testImplementation(libs.kotlinx.coroutines.test)
}
