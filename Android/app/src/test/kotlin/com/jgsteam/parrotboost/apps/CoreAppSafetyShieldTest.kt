package com.jgsteam.parrotboost.apps

import com.jgsteam.parrotboost.engine.ProcessKillerEngine
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CoreAppSafetyShieldTest {

    @Test
    fun protectsTelephonyCameraClockSystemAndAndroidCore() {
        val critical = listOf(
            "android",
            "com.android.phone",
            "com.android.server.telecom",
            "com.android.providers.telephony",
            "com.android.systemui",
            "com.android.settings",
            "com.android.deskclock",
            "com.sec.android.app.camera",
            "com.android.bluetooth",
            "com.android.wifi.resources",
            "com.samsung.android.biometrics.app.setting",
            "com.android.vending",
            "com.google.android.gms",
            "com.google.android.gsf",
            "com.sec.android.app.launcher",
            "com.miui.securitycenter",
            "com.huawei.systemmanager",
            "com.jgsteam.parrotboost"
        )
        for (pkg in critical) {
            assertTrue("Expected $pkg to be protected", CoreAppSafetyShield.isProtectedCorePackage(pkg))
        }
    }

    @Test
    fun allowsKillingMultiBrandOemThrottlersAndBloatWhileProtectingOs() {
        val killableOem = listOf(
            "com.samsung.android.game.gos",
            "com.samsung.android.lool",
            "com.sec.android.sdhms",
            "com.samsung.android.bixby.wakeup",
            "com.facebook.services",
            "com.microsoft.appmanager",
            "com.xiaomi.joyose",
            "com.miui.msa.global",
            "com.huawei.appmarket",
            "com.sonymobile.entrance",
            "com.lge.lgworld",
            "com.google.android.apps.maps",
            "com.android.providers.downloads",
            "com.android.vending"
        )
        for (pkg in killableOem) {
            assertFalse("Expected $pkg to be killable in background", CoreAppSafetyShield.isProtectedForBackgroundKill(pkg))
        }
        assertTrue(CoreAppSafetyShield.isProtectedForBackgroundKill("com.android.phone"))
        assertTrue(CoreAppSafetyShield.isProtectedForBackgroundKill("com.android.systemui"))
        assertTrue(CoreAppSafetyShield.isProtectedForBackgroundKill("com.sec.android.app.camera"))
        assertTrue(CoreAppSafetyShield.isProtectedForBackgroundKill("com.jgsteam.parrotboost"))
    }

    @Test
    fun capsKeptUserBackgroundAppsAtMaximumThree() {
        val opened = listOf(
            "com.google.android.youtube",
            "com.instagram.android",
            "com.facebook.katana",
            "com.whatsapp",
            "com.zhiliaoapp.musically"
        )
        val kept = ProcessKillerEngine.capKeepPackages(opened)
        assertEquals(3, kept.size)
        assertTrue("com.google.android.youtube" in kept)
        assertTrue("com.instagram.android" in kept)
        assertTrue("com.facebook.katana" in kept)
        assertFalse("com.whatsapp" in kept)
    }

    @Test
    fun protectsDynamicActiveLauncherAndKeyboard() {
        val dynamic = setOf("com.custom.launcher", "com.custom.keyboard")
        assertTrue(CoreAppSafetyShield.isProtectedCorePackage("com.custom.launcher", dynamic))
        assertTrue(CoreAppSafetyShield.isProtectedCorePackage("com.custom.keyboard", dynamic))
    }

    @Test
    fun allowsNormalUserAppsAndBloatwareToBeRemoved() {
        val removable = listOf(
            "com.facebook.katana",
            "com.zhiliaoapp.musically",
            "com.netflix.mediaclient",
            "com.spotify.music",
            "com.example.randomgame"
        )
        for (pkg in removable) {
            assertFalse("Expected $pkg to be removable", CoreAppSafetyShield.isProtectedCorePackage(pkg))
        }
    }

    @Test
    fun detectsSamsungAndOemBloatCandidatesWhileProtectingSamsungCore() {
        assertTrue(CoreAppSafetyShield.isOemBloatCandidate("com.samsung.android.game.gos"))
        assertTrue(CoreAppSafetyShield.isOemBloatCandidate("com.samsung.android.bixby.agent"))
        assertTrue(CoreAppSafetyShield.isOemBloatCandidate("com.samsung.android.lool"))
        assertTrue(CoreAppSafetyShield.isOemBloatCandidate("com.sec.android.sdhms"))
        assertTrue(CoreAppSafetyShield.isOemBloatCandidate("com.facebook.services"))
        assertFalse(CoreAppSafetyShield.isOemBloatCandidate("com.sec.android.app.camera"))
        assertFalse(CoreAppSafetyShield.isOemBloatCandidate("com.samsung.android.dialer"))
        assertTrue(CoreAppSafetyShield.isProtectedCorePackage("com.samsung.android.app.aodservice"))
        assertTrue(CoreAppSafetyShield.isProtectedCorePackage("com.sec.android.app.launcher"))
    }
}
