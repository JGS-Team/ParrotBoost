package com.jgsteam.parrotboost.engine

import java.io.File
import java.util.concurrent.TimeUnit

object RootShellHelper {

    private val SU_PATHS = arrayOf(
        "/system/bin/su",
        "/system/xbin/su",
        "/sbin/su",
        "/product/bin/su",
        "/apex/com.android.runtime/bin/su"
    )

    private fun hasSuBinary(): Boolean {
        return SU_PATHS.any { path ->
            try {
                File(path).exists()
            } catch (_: Throwable) {
                false
            }
        }
    }

    fun tryRootForceStop(packages: Collection<String>): Boolean {
        if (packages.isEmpty()) return false
        return tryRootShellCommand(packages.joinToString("; ") { "am force-stop $it" }, timeoutSeconds = 4)
    }

    fun tryRootSetEnabled(packageName: String, enabled: Boolean): Boolean {
        val sub = if (enabled) "pm enable $packageName" else "pm disable-user --user 0 $packageName"
        return tryRootShellCommand(sub, timeoutSeconds = 3)
    }

    fun tryRootShellCommand(command: String, timeoutSeconds: Long = 4): Boolean {
        if (command.isBlank() || !hasSuBinary()) return false
        return try {
            val proc = ProcessBuilder("su", "-c", command).start()
            val exited = proc.waitFor(timeoutSeconds, TimeUnit.SECONDS)
            if (!exited) {
                proc.destroyForcibly()
                false
            } else {
                proc.exitValue() == 0
            }
        } catch (_: Throwable) {
            false
        }
    }
}
