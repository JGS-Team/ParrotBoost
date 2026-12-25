package com.jgsteam.parrotboost.engine

import android.accessibilityservice.AccessibilityService
import android.app.ActivityOptions
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.view.Gravity
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.widget.ImageView
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.apps.CoreAppSafetyShield
import com.jgsteam.parrotboost.data.PrefsManager
import java.util.ArrayDeque

enum class PackageActionOutcome {
    SUCCESS,
    FALLBACK_FORCE_STOPPED,
    OS_BUTTON_LOCKED,
    AUTO_RESTARTED_BY_OS,
    TIMEOUT
}

data class AccessibilityBatchReport(
    val successCount: Int,
    val outcomes: Map<String, PackageActionOutcome>
)

class ForceStopAccessibilityService : AccessibilityService() {

    private enum class ActionMode {
        FORCE_STOP,
        DISABLE_APP,
        ENABLE_APP
    }

    private data class MatchedButton(
        val node: AccessibilityNodeInfo,
        val isEnabled: Boolean
    )

    private val mainHandler = Handler(Looper.getMainLooper())
    private val queue = ArrayDeque<String>()
    private val outcomes = LinkedHashMap<String, PackageActionOutcome>()

    private var isProcessingQueue = false
    private var actionMode = ActionMode.FORCE_STOP
    private var currentTargetPkg: String? = null
    private var currentExpectedLabel: String = ""
    private var waitingForConfirmDialog = false
    private var scrolledCurrentScreen = false
    private var triedFallbackForceStop = false
    private var usedFallbackForceStop = false
    private var clickRetryDone = false
    private var packageOpenedAtMs = 0L
    private var actionClickedAtMs = 0L
    private var confirmClickedAtMs = 0L
    private var successCount = 0
    private var onBatchComplete: ((AccessibilityBatchReport) -> Unit)? = null

    private var prefs: PrefsManager? = null
    private var dynamicCoreCache: Set<String> = emptySet()

    private var frozenOverlayView: ImageView? = null
    private var frozenBitmap: Bitmap? = null

    private val pollWindowRunnable = object : Runnable {
        override fun run() {
            if (!isProcessingQueue) return
            try {
                inspectAndDriveCurrentPackage()
            } catch (_: Throwable) {
            }
            if (isProcessingQueue) {
                mainHandler.postDelayed(this, 65L)
            }
        }
    }

    private val stepTimeoutRunnable = Runnable {
        val pkg = currentTargetPkg
        if (pkg != null && !outcomes.containsKey(pkg)) {
            if (isDesiredOsStateReached(pkg, actionMode)) {
                outcomes[pkg] = PackageActionOutcome.SUCCESS
                successCount++
            } else if (usedFallbackForceStop && isPackageForceStopped(pkg)) {
                outcomes[pkg] = PackageActionOutcome.FALLBACK_FORCE_STOPPED
                successCount++
            } else {
                outcomes[pkg] = PackageActionOutcome.TIMEOUT
            }
        }
        advanceToNextPackage()
    }

    override fun onServiceConnected() {
        super.onServiceConnected()
        instance = this
        prefs = PrefsManager(applicationContext).also {
            it.autoForceStopEnabled = true
        }
        dynamicCoreCache = CoreAppSafetyShield.resolveDynamicProtectedPackages(applicationContext)
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        mainHandler.removeCallbacksAndMessages(null)
        removeFrozenScreenImmediate()
        super.onDestroy()
    }

    override fun onInterrupt() {
        finishQueue()
    }

    fun requestDisableSelf() {
        if (instance === this) instance = null
        mainHandler.removeCallbacksAndMessages(null)
        removeFrozenScreenImmediate()
        disableSelf()
    }

    fun startForceStopBatch(
        packages: List<String>,
        frozenScreen: Bitmap?,
        onComplete: (AccessibilityBatchReport) -> Unit
    ) {
        startActionBatch(ActionMode.FORCE_STOP, packages, frozenScreen, onComplete)
    }

    fun startDisablePackage(
        packageName: String,
        frozenScreen: Bitmap?,
        onComplete: (AccessibilityBatchReport) -> Unit
    ) {
        startActionBatch(ActionMode.DISABLE_APP, listOf(packageName), frozenScreen, onComplete)
    }

    fun startEnablePackage(
        packageName: String,
        frozenScreen: Bitmap?,
        onComplete: (AccessibilityBatchReport) -> Unit
    ) {
        startActionBatch(ActionMode.ENABLE_APP, listOf(packageName), frozenScreen, onComplete)
    }

    private fun startActionBatch(
        mode: ActionMode,
        packages: List<String>,
        frozenScreen: Bitmap?,
        onComplete: (AccessibilityBatchReport) -> Unit
    ) {
        mainHandler.post {
            if (packages.isEmpty()) {
                onComplete(AccessibilityBatchReport(0, emptyMap()))
                return@post
            }
            mainHandler.removeCallbacks(pollWindowRunnable)
            mainHandler.removeCallbacks(stepTimeoutRunnable)
            actionMode = mode
            queue.clear()
            outcomes.clear()
            for (pkg in packages) {
                if (isDesiredOsStateReached(pkg, mode)) {
                    outcomes[pkg] = PackageActionOutcome.SUCCESS
                } else {
                    queue.add(pkg)
                }
            }
            successCount = outcomes.size
            if (queue.isEmpty()) {
                if (frozenScreen != null && !frozenScreen.isRecycled) {
                    frozenScreen.recycle()
                }
                onComplete(AccessibilityBatchReport(successCount, HashMap(outcomes)))
                return@post
            }

            onBatchComplete = onComplete
            isProcessingQueue = true
            showSeamlessFrozenScreen(frozenScreen)
            advanceToNextPackage()
            mainHandler.postDelayed(pollWindowRunnable, 75L)
        }
    }

    private fun showSeamlessFrozenScreen(snapshot: Bitmap?) {
        removeFrozenScreenImmediate()
        if (snapshot == null || snapshot.isRecycled) return
        val wm = getSystemService(Context.WINDOW_SERVICE) as? WindowManager ?: return

        val iv = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_XY
            alpha = 0.99f
            isClickable = true
            isFocusable = false
            setImageBitmap(snapshot)
        }

        val lp = WindowManager.LayoutParams(
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.MATCH_PARENT,
            WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
                WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or
                WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT
        ).apply {
            gravity = Gravity.FILL
            alpha = 0.99f
        }

        try {
            wm.addView(iv, lp)
            frozenOverlayView = iv
            frozenBitmap = snapshot
        } catch (_: Throwable) {
        }
    }

    private fun removeFrozenScreenImmediate() {
        val view = frozenOverlayView
        val bmp = frozenBitmap
        frozenOverlayView = null
        frozenBitmap = null
        if (view != null) {
            view.setImageDrawable(null)
            val wm = getSystemService(Context.WINDOW_SERVICE) as? WindowManager
            try {
                wm?.removeViewImmediate(view)
            } catch (_: Throwable) {
                try {
                    wm?.removeView(view)
                } catch (_: Throwable) {
                }
            }
        }
        if (bmp != null && !bmp.isRecycled) {
            try {
                bmp.recycle()
            } catch (_: Throwable) {
            }
        }
    }

    private fun isPackageForceStopped(pkg: String): Boolean {
        return try {
            val ai = packageManager.getApplicationInfo(pkg, 0)
            !ai.enabled || (ai.flags and ApplicationInfo.FLAG_STOPPED) != 0
        } catch (_: Throwable) {
            true
        }
    }

    private fun isDesiredOsStateReached(pkg: String, mode: ActionMode): Boolean {
        return try {
            val ai = packageManager.getApplicationInfo(pkg, 0)
            when (mode) {
                ActionMode.FORCE_STOP -> !ai.enabled || (ai.flags and ApplicationInfo.FLAG_STOPPED) != 0
                ActionMode.DISABLE_APP -> !ai.enabled
                ActionMode.ENABLE_APP -> ai.enabled
            }
        } catch (_: Throwable) {
            true
        }
    }

    private fun advanceToNextPackage() {
        mainHandler.removeCallbacks(stepTimeoutRunnable)
        waitingForConfirmDialog = false
        scrolledCurrentScreen = false
        triedFallbackForceStop = false
        usedFallbackForceStop = false
        clickRetryDone = false
        actionClickedAtMs = 0L
        confirmClickedAtMs = 0L

        while (true) {
            val next = queue.poll()
            if (next == null) {
                finishQueue()
                return
            }
            if (isDesiredOsStateReached(next, actionMode)) {
                outcomes[next] = PackageActionOutcome.SUCCESS
                successCount++
                continue
            }

            currentTargetPkg = next
            currentExpectedLabel = try {
                val ai = packageManager.getApplicationInfo(next, 0)
                packageManager.getApplicationLabel(ai).toString().trim().lowercase()
            } catch (_: Throwable) {
                ""
            }
            packageOpenedAtMs = SystemClock.elapsedRealtime()

            try {
                val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                    data = Uri.fromParts("package", next, null)
                    addFlags(
                        Intent.FLAG_ACTIVITY_NEW_TASK or
                            Intent.FLAG_ACTIVITY_CLEAR_TOP or
                            Intent.FLAG_ACTIVITY_NO_ANIMATION or
                            Intent.FLAG_ACTIVITY_EXCLUDE_FROM_RECENTS
                    )
                }
                val noAnim = ActivityOptions.makeCustomAnimation(this, 0, 0).toBundle()
                startActivity(intent, noAnim)
                val timeoutMs = if (outcomes.isEmpty()) 4400L else 3500L
                mainHandler.postDelayed(stepTimeoutRunnable, timeoutMs)
                return
            } catch (_: Throwable) {
                outcomes[next] = PackageActionOutcome.OS_BUTTON_LOCKED
            }
        }
    }

    private fun finishQueue() {
        mainHandler.removeCallbacks(pollWindowRunnable)
        mainHandler.removeCallbacks(stepTimeoutRunnable)
        if (!isProcessingQueue && frozenOverlayView == null && onBatchComplete == null) return

        isProcessingQueue = false
        waitingForConfirmDialog = false
        currentTargetPkg = null
        val report = AccessibilityBatchReport(successCount, HashMap(outcomes))
        val cb = onBatchComplete
        onBatchComplete = null

        try {
            val backIntent = Intent(this, MainActivity::class.java).apply {
                addFlags(
                    Intent.FLAG_ACTIVITY_NEW_TASK or
                        Intent.FLAG_ACTIVITY_SINGLE_TOP or
                        Intent.FLAG_ACTIVITY_CLEAR_TOP or
                        Intent.FLAG_ACTIVITY_NO_ANIMATION
                )
            }
            val noAnim = ActivityOptions.makeCustomAnimation(this, 0, 0).toBundle()
            startActivity(backIntent, noAnim)
        } catch (_: Throwable) {
        }

        waitForSelfReturnAndCleanup(0, report, cb)
    }

    private fun waitForSelfReturnAndCleanup(
        attempt: Int,
        report: AccessibilityBatchReport,
        cb: ((AccessibilityBatchReport) -> Unit)?
    ) {
        val activePkg = try {
            rootInActiveWindow?.packageName?.toString().orEmpty()
        } catch (_: Throwable) {
            ""
        }
        val readyToReveal = activePkg == packageName || attempt >= 8
        if (readyToReveal) {
            mainHandler.postDelayed({
                removeFrozenScreenImmediate()
                cb?.invoke(report)
            }, 60L)
        } else {
            mainHandler.postDelayed({
                waitForSelfReturnAndCleanup(attempt + 1, report, cb)
            }, 50L)
        }
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event == null) return
        val pkgName = event.packageName?.toString().orEmpty()

        if (!isProcessingQueue) {
            if (event.eventType == AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED &&
                pkgName.isNotBlank() &&
                pkgName != packageName &&
                !pkgName.contains("settings", ignoreCase = true) &&
                !pkgName.contains("systemui", ignoreCase = true) &&
                !pkgName.contains("packageinstaller", ignoreCase = true) &&
                !CoreAppSafetyShield.isProtectedCorePackage(pkgName, dynamicCoreCache)
            ) {
                prefs?.recordUserOpenedApp(pkgName)
            }
        }
    }

    private fun isSettingsOrDialogPackage(pkg: String): Boolean {
        if (pkg == "android") return true
        return pkg.contains("settings", ignoreCase = true) ||
            pkg.contains("packageinstaller", ignoreCase = true) ||
            pkg.contains("securitycenter", ignoreCase = true) ||
            pkg.contains("systemmanager", ignoreCase = true) ||
            pkg.contains("safecenter", ignoreCase = true) ||
            pkg.contains("phonemanager", ignoreCase = true) ||
            pkg.contains("appmanager", ignoreCase = true) ||
            pkg.contains("oplus", ignoreCase = true) ||
            pkg.contains("coloros", ignoreCase = true) ||
            pkg.contains("permission", ignoreCase = true) ||
            pkg == "com.iqoo.secure" ||
            pkg == "com.samsung.android.lool"
    }

    private fun collectTargetWindowRoots(): List<AccessibilityNodeInfo> {
        val result = ArrayList<AccessibilityNodeInfo>(4)
        val selfPkg = packageName
        try {
            val winList = windows
            if (!winList.isNullOrEmpty()) {
                val sorted = winList.sortedByDescending { it.layer }
                for (w in sorted) {
                    val r = w.root ?: continue
                    val pkg = r.packageName?.toString().orEmpty()
                    if (pkg.isBlank() || pkg == selfPkg || !isSettingsOrDialogPackage(pkg)) continue
                    result.add(r)
                }
            }
        } catch (_: Throwable) {
        }

        val active = try {
            rootInActiveWindow
        } catch (_: Throwable) {
            null
        }
        if (active != null) {
            val pkg = active.packageName?.toString().orEmpty()
            if (pkg.isNotBlank() && pkg != selfPkg && isSettingsOrDialogPackage(pkg) &&
                result.none { it == active }
            ) {
                result.add(0, active)
            }
        }
        return result
    }

    private fun inspectAndDriveCurrentPackage() {
        if (!isProcessingQueue) return
        val pkg = currentTargetPkg ?: return

        if (isDesiredOsStateReached(pkg, actionMode)) {
            outcomes[pkg] = PackageActionOutcome.SUCCESS
            successCount++
            advanceToNextPackage()
            return
        }
        if (usedFallbackForceStop && isPackageForceStopped(pkg)) {
            outcomes[pkg] = PackageActionOutcome.FALLBACK_FORCE_STOPPED
            successCount++
            advanceToNextPackage()
            return
        }

        val now = SystemClock.elapsedRealtime()
        val elapsed = now - packageOpenedAtMs
        if (elapsed < 85L) return

        val roots = collectTargetWindowRoots()
        if (roots.isEmpty()) return

        if (waitingForConfirmDialog) {
            for (winRoot in roots) {
                val confirmBtn = findPositiveConfirmButtonInDialogWindow(winRoot)
                if (confirmBtn != null && confirmBtn.isEnabled) {
                    if (now - confirmClickedAtMs >= 200L) {
                        confirmClickedAtMs = now
                        performClick(confirmBtn)
                    }
                    return
                }
            }
        }

        if (waitingForConfirmDialog) {
            if (confirmClickedAtMs > 0L) {
                if (now - confirmClickedAtMs >= 750L) {
                    if (isDesiredOsStateReached(pkg, actionMode)) {
                        outcomes[pkg] = PackageActionOutcome.SUCCESS
                        successCount++
                    } else if (usedFallbackForceStop && isPackageForceStopped(pkg)) {
                        outcomes[pkg] = PackageActionOutcome.FALLBACK_FORCE_STOPPED
                        successCount++
                    } else {
                        outcomes[pkg] = PackageActionOutcome.AUTO_RESTARTED_BY_OS
                    }
                    advanceToNextPackage()
                }
                return
            }

            if (now - actionClickedAtMs >= 650L) {
                if (!clickRetryDone) {
                    clickRetryDone = true
                    waitingForConfirmDialog = false
                } else {
                    outcomes[pkg] = PackageActionOutcome.TIMEOUT
                    advanceToNextPackage()
                    return
                }
            } else {
                return
            }
        }

        val confirmedRoot = if (currentExpectedLabel.isNotBlank()) {
            roots.firstOrNull { win ->
                treeContainsHeaderText(win, currentExpectedLabel, pkg.lowercase(), 0)
            }
        } else {
            null
        }
        val labelConfirmed = confirmedRoot != null || currentExpectedLabel.isBlank()
        val mainRoot = confirmedRoot ?: if (elapsed >= 2100L) {
            roots.firstOrNull()
        } else {
            null
        }
        if (mainRoot == null) return

        if (actionMode == ActionMode.ENABLE_APP) {
            val enableMatch = findActionButton(mainRoot, ENABLE_EXACT_LABELS, ENABLE_VIEW_IDS)
            if (enableMatch != null && enableMatch.isEnabled) {
                actionClickedAtMs = now
                confirmClickedAtMs = now
                waitingForConfirmDialog = true
                performClick(enableMatch.node)
                return
            }
            if (elapsed >= 2600L) {
                outcomes[pkg] = PackageActionOutcome.TIMEOUT
                advanceToNextPackage()
            }
            return
        }

        val effectiveForceStop = actionMode == ActionMode.FORCE_STOP || triedFallbackForceStop
        val targetLabels = if (effectiveForceStop) FORCE_STOP_EXACT_LABELS else DISABLE_EXACT_LABELS
        val targetIds = if (effectiveForceStop) FORCE_STOP_VIEW_IDS else DISABLE_VIEW_IDS

        val matched = findActionButton(mainRoot, targetLabels, targetIds)
        if (matched != null) {
            if (matched.isEnabled) {
                waitingForConfirmDialog = true
                actionClickedAtMs = now
                performClick(matched.node)
                return
            } else if (labelConfirmed && elapsed >= 650L) {
                if (actionMode == ActionMode.DISABLE_APP && !triedFallbackForceStop) {
                    val fsBtn = findActionButton(mainRoot, FORCE_STOP_EXACT_LABELS, FORCE_STOP_VIEW_IDS)
                    if (fsBtn != null && fsBtn.isEnabled) {
                        triedFallbackForceStop = true
                        usedFallbackForceStop = true
                        waitingForConfirmDialog = true
                        actionClickedAtMs = now
                        performClick(fsBtn.node)
                        return
                    }
                }
                outcomes[pkg] = PackageActionOutcome.OS_BUTTON_LOCKED
                advanceToNextPackage()
                return
            }
        } else {
            if (!scrolledCurrentScreen && elapsed >= 500L) {
                scrolledCurrentScreen = true
                scrollFirstScrollable(mainRoot)
                return
            }
            if (elapsed >= 2600L) {
                if (actionMode == ActionMode.DISABLE_APP && !triedFallbackForceStop) {
                    val fsBtn = findActionButton(mainRoot, FORCE_STOP_EXACT_LABELS, FORCE_STOP_VIEW_IDS)
                    if (fsBtn != null && fsBtn.isEnabled) {
                        triedFallbackForceStop = true
                        usedFallbackForceStop = true
                        waitingForConfirmDialog = true
                        actionClickedAtMs = now
                        performClick(fsBtn.node)
                        return
                    }
                }
                outcomes[pkg] = PackageActionOutcome.TIMEOUT
                advanceToNextPackage()
            }
        }
    }

    private fun performClick(node: AccessibilityNodeInfo): Boolean {
        var cur: AccessibilityNodeInfo? = node
        var depth = 0
        while (cur != null && depth < 6) {
            if (cur.isClickable || cur.actionList.contains(AccessibilityNodeInfo.AccessibilityAction.ACTION_CLICK)) {
                if (cur.performAction(AccessibilityNodeInfo.ACTION_CLICK)) return true
            }
            cur = cur.parent
            depth++
        }
        return node.performAction(AccessibilityNodeInfo.ACTION_CLICK)
    }

    private fun treeContainsHeaderText(
        node: AccessibilityNodeInfo,
        labelLower: String,
        pkgLower: String,
        depth: Int
    ): Boolean {
        if (depth > 22) return false
        val t = node.text?.toString()?.trim()?.lowercase().orEmpty()
        val d = node.contentDescription?.toString()?.trim()?.lowercase().orEmpty()
        if (t == labelLower || d == labelLower || t == pkgLower) {
            return true
        }
        if (t.length > labelLower.length && t.contains(pkgLower)) {
            return true
        }
        val count = node.childCount
        for (i in 0 until count) {
            val child = node.getChild(i) ?: continue
            if (treeContainsHeaderText(child, labelLower, pkgLower, depth + 1)) return true
        }
        return false
    }

    private fun findPositiveConfirmButtonInDialogWindow(winRoot: AccessibilityNodeInfo): AccessibilityNodeInfo? {
        val hasAlertTitle = try {
            !winRoot.findAccessibilityNodeInfosByViewId("android:id/alertTitle").isNullOrEmpty() ||
                !winRoot.findAccessibilityNodeInfosByViewId("android:id/message").isNullOrEmpty()
        } catch (_: Throwable) {
            false
        }

        val clickables = ArrayList<Pair<AccessibilityNodeInfo, Set<String>>>()
        collectClickableNodesWithLabels(winRoot, clickables, 0)
        if (clickables.isEmpty()) return null

        val hasCancelBtn = clickables.any { (_, labels) ->
            labels.any { it in CANCEL_EXACT_LABELS }
        }
        val allowUninstallConfirm = actionMode == ActionMode.DISABLE_APP && (hasCancelBtn || hasAlertTitle)

        val byId = try {
            winRoot.findAccessibilityNodeInfosByViewId("android:id/button1")
        } catch (_: Throwable) {
            null
        }
        if (!byId.isNullOrEmpty() && (hasAlertTitle || hasCancelBtn)) {
            val btn = byId.firstOrNull { node ->
                if (!isNodeClickable(node) || !node.isEnabled) return@firstOrNull false
                val labels = HashSet<String>()
                collectDescendantLabels(node, labels, 0)
                labels.none { it in CANCEL_EXACT_LABELS } &&
                    (labels.any { it in CONFIRM_ALL_EXACT_LABELS } ||
                        (allowUninstallConfirm && labels.any { it in FACTORY_UNINSTALL_CONFIRM_LABELS }))
            }
            if (btn != null) return btn
        }

        for ((node, labels) in clickables) {
            if (!node.isEnabled) continue
            if (labels.any { it in CANCEL_EXACT_LABELS }) continue
            if (labels.any { it in DIALOG_ONLY_CONFIRM_LABELS }) {
                return node
            }
            if ((hasCancelBtn || hasAlertTitle) &&
                (labels.any { it in CONFIRM_ALL_EXACT_LABELS } ||
                    (allowUninstallConfirm && labels.any { it in FACTORY_UNINSTALL_CONFIRM_LABELS }))
            ) {
                return node
            }
        }
        return null
    }

    private fun findActionButton(
        root: AccessibilityNodeInfo,
        targetExactLabels: Set<String>,
        knownViewIds: List<String>
    ): MatchedButton? {
        for (id in knownViewIds) {
            val nodes = try {
                root.findAccessibilityNodeInfosByViewId(id)
            } catch (_: Throwable) {
                null
            }
            if (!nodes.isNullOrEmpty()) {
                for (n in nodes) {
                    val labels = HashSet<String>()
                    collectDescendantLabels(n, labels, 0)
                    if (labels.any { it in targetExactLabels }) {
                        val clickable = resolveClickableAncestor(n) ?: n
                        return MatchedButton(clickable, clickable.isEnabled && n.isEnabled)
                    }
                }
            }
        }

        val clickables = ArrayList<Pair<AccessibilityNodeInfo, Set<String>>>()
        collectClickableNodesWithLabels(root, clickables, 0)
        var disabledCandidate: MatchedButton? = null

        for ((node, labels) in clickables) {
            if (labels.any { it in targetExactLabels }) {
                if (node.isEnabled) {
                    return MatchedButton(node, true)
                } else if (disabledCandidate == null) {
                    disabledCandidate = MatchedButton(node, false)
                }
            }
        }

        val leafMatch = findByExactTextLeaf(root, targetExactLabels, 0)
        if (leafMatch != null) return leafMatch

        return disabledCandidate
    }

    private fun findByExactTextLeaf(
        node: AccessibilityNodeInfo,
        targetExactLabels: Set<String>,
        depth: Int
    ): MatchedButton? {
        if (depth > 26) return null
        val txt = normalizeLabel(node.text)
        val desc = normalizeLabel(node.contentDescription)
        if ((txt in targetExactLabels) || (desc in targetExactLabels)) {
            val clickable = resolveClickableAncestor(node)
            if (clickable != null) {
                return MatchedButton(clickable, clickable.isEnabled && node.isEnabled)
            }
        }
        val count = node.childCount
        for (i in 0 until count) {
            val child = node.getChild(i) ?: continue
            val found = findByExactTextLeaf(child, targetExactLabels, depth + 1)
            if (found != null) return found
        }
        return null
    }

    private fun collectClickableNodesWithLabels(
        node: AccessibilityNodeInfo,
        out: MutableList<Pair<AccessibilityNodeInfo, Set<String>>>,
        depth: Int
    ) {
        if (depth > 26) return
        if (isNodeClickable(node)) {
            val labels = HashSet<String>(4)
            collectDescendantLabels(node, labels, 0)
            if (labels.isNotEmpty() && labels.size <= 5) {
                out.add(node to labels)
            }
        }
        val count = node.childCount
        for (i in 0 until count) {
            val child = node.getChild(i) ?: continue
            collectClickableNodesWithLabels(child, out, depth + 1)
        }
    }

    private fun collectDescendantLabels(
        node: AccessibilityNodeInfo,
        out: MutableSet<String>,
        depth: Int
    ) {
        if (depth > 4 || out.size > 6) return
        val t = normalizeLabel(node.text)
        if (t.isNotEmpty()) out.add(t)
        val d = normalizeLabel(node.contentDescription)
        if (d.isNotEmpty()) out.add(d)
        val count = node.childCount
        for (i in 0 until count) {
            val child = node.getChild(i) ?: continue
            collectDescendantLabels(child, out, depth + 1)
        }
    }

    private fun isNodeClickable(node: AccessibilityNodeInfo): Boolean {
        if (node.isClickable) return true
        val cls = node.className?.toString().orEmpty()
        if (cls.endsWith("Button", ignoreCase = true)) return true
        return node.actionList.contains(AccessibilityNodeInfo.AccessibilityAction.ACTION_CLICK)
    }

    private fun resolveClickableAncestor(node: AccessibilityNodeInfo): AccessibilityNodeInfo? {
        var cur: AccessibilityNodeInfo? = node
        var depth = 0
        while (cur != null && depth < 6) {
            if (isNodeClickable(cur)) return cur
            cur = cur.parent
            depth++
        }
        return null
    }

    private fun normalizeLabel(raw: CharSequence?): String {
        if (raw == null) return ""
        return raw.toString()
            .replace('\u2019', '\'')
            .replace('\n', ' ')
            .trim()
            .lowercase()
    }

    private fun scrollFirstScrollable(node: AccessibilityNodeInfo): Boolean {
        if (node.isScrollable) {
            return node.performAction(AccessibilityNodeInfo.ACTION_SCROLL_FORWARD)
        }
        for (i in 0 until node.childCount) {
            val child = node.getChild(i) ?: continue
            if (scrollFirstScrollable(child)) return true
        }
        return false
    }

    companion object {
        @Volatile
        var instance: ForceStopAccessibilityService? = null
            private set

        private val FORCE_STOP_VIEW_IDS = listOf(
            "com.android.settings:id/force_stop_button",
            "com.android.settings:id/button3",
            "com.android.settings:id/action_button3",
            "com.android.settings:id/right_button",
            "com.android.settings:id/button2",
            "com.android.settings:id/action_button2",
            "com.miui.securitycenter:id/am_force_stop"
        )

        private val DISABLE_VIEW_IDS = listOf(
            "com.android.settings:id/disable_button",
            "com.android.settings:id/button2",
            "com.android.settings:id/action_button2",
            "com.android.settings:id/middle_button",
            "com.android.settings:id/button1",
            "com.android.settings:id/left_button",
            "com.android.settings:id/action_button1"
        )

        private val ENABLE_VIEW_IDS = DISABLE_VIEW_IDS

        private val FORCE_STOP_EXACT_LABELS = setOf(
            "force stop",
            "end",
            "wymuś zatrzymanie",
            "wymuś zamknięcie",
            "zatrzymaj",
            "tving stopp",
            "avslutt",
            "stopp erzwingen",
            "beenden",
            "forcer l'arrêt",
            "強制停止",
            "強制終了",
            "强行停止",
            "结束运行"
        )

        private val DISABLE_EXACT_LABELS = setOf(
            "disable",
            "disable app",
            "turn off",
            "wyłącz",
            "deaktiver",
            "slå av",
            "deaktivieren",
            "désactiver",
            "無効にする",
            "無効",
            "停用",
            "禁用"
        )

        private val ENABLE_EXACT_LABELS = setOf(
            "enable",
            "turn on",
            "włącz",
            "aktiver",
            "slå på",
            "aktivieren",
            "activer",
            "有効にする",
            "有効",
            "启用"
        )

        private val CANCEL_EXACT_LABELS = setOf(
            "cancel",
            "anuluj",
            "avbryt",
            "abbrechen",
            "annuler",
            "キャンセル",
            "取消"
        )

        private val DIALOG_ONLY_CONFIRM_LABELS = setOf(
            "ok",
            "yes",
            "tak",
            "disable app",
            "wyłącz aplikację",
            "deaktiver app",
            "app deaktivieren",
            "désactiver l'application",
            "désactiver l'appli",
            "アプリを無効にする",
            "停用应用",
            "确定",
            "确认"
        )

        private val CONFIRM_ALL_EXACT_LABELS = DIALOG_ONLY_CONFIRM_LABELS +
            FORCE_STOP_EXACT_LABELS +
            DISABLE_EXACT_LABELS +
            setOf("replace", "zastąp")

        private val FACTORY_UNINSTALL_CONFIRM_LABELS = setOf(
            "uninstall",
            "odinstaluj",
            "avinstaller",
            "deinstallieren",
            "désinstaller",
            "アンインストール",
            "卸载"
        )

        fun isEnabled(context: Context): Boolean {
            if (instance != null) return true
            val enabledServices = Settings.Secure.getString(
                context.contentResolver,
                Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES
            ) ?: return false
            return enabledServices.contains(context.packageName, ignoreCase = true) &&
                enabledServices.contains(ForceStopAccessibilityService::class.java.simpleName, ignoreCase = true)
        }
    }
}
