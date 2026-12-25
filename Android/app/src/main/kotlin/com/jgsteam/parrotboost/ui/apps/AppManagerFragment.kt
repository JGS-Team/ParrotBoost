package com.jgsteam.parrotboost.ui.apps

import android.content.Context
import android.content.Intent
import android.graphics.drawable.Drawable
import android.net.Uri
import android.os.Bundle
import android.os.Process
import android.provider.Settings
import android.text.Editable
import android.text.TextWatcher
import android.util.LruCache
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.apps.AppCategory
import com.jgsteam.parrotboost.apps.AppUninstallEngine
import com.jgsteam.parrotboost.apps.ManagedAppItem
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.FragmentAppsBinding
import com.jgsteam.parrotboost.databinding.ItemAppRowBinding
import com.jgsteam.parrotboost.engine.ProcessKillerEngine
import com.jgsteam.parrotboost.engine.ToggleAppResult
import com.jgsteam.parrotboost.gamemode.GameEnvironmentController
import com.jgsteam.parrotboost.gamemode.GameModeForegroundService
import com.jgsteam.parrotboost.sync.PcSyncManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale

class AppManagerFragment : Fragment() {

    private var _binding: FragmentAppsBinding? = null
    private val binding get() = _binding!!

    private lateinit var prefs: PrefsManager
    private lateinit var engine: AppUninstallEngine
    private lateinit var killer: ProcessKillerEngine
    private lateinit var adapter: AppsAdapter

    private var allInstalledApps: List<ManagedAppItem> = emptyList()
    private var runningApps: List<ManagedAppItem> = emptyList()
    private var selectedCategory: AppCategory = AppCategory.RUNNING
    private var searchQuery: String = ""

    private val iconCache = LruCache<String, Drawable>(48)

    private val appActionLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) {
        reloadApps()
    }

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentAppsBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        val ctx = requireContext()
        prefs = PrefsManager(ctx)
        engine = AppUninstallEngine(ctx, prefs)
        killer = ProcessKillerEngine(ctx, prefs)

        adapter = AppsAdapter(
            scope = viewLifecycleOwner.lifecycleScope,
            iconCache = iconCache,
            appContext = ctx.applicationContext,
            sizeFormatter = engine::formatSize,
            onActionClick = ::onAppActionClicked,
            onProtectedClick = { item ->
                Toast.makeText(
                    requireContext(),
                    getString(R.string.apps_protected_toast, item.label),
                    Toast.LENGTH_SHORT
                ).show()
            }
        )

        binding.rvApps.layoutManager = LinearLayoutManager(ctx)
        binding.rvApps.adapter = adapter

        binding.chipGroupFilter.setOnCheckedStateChangeListener { _, checkedIds ->
            val id = checkedIds.firstOrNull() ?: R.id.chipRunningApps
            selectedCategory = when (id) {
                R.id.chipUserApps -> AppCategory.USER
                R.id.chipBloatApps -> AppCategory.PREINSTALLED_BLOAT
                R.id.chipProtectedApps -> AppCategory.PROTECTED_CORE
                else -> AppCategory.RUNNING
            }
            applyFilter()
        }

        binding.btnForceStopAll.setOnClickListener {
            val selfPkg = requireContext().packageName
            val targets = runningApps.map { it.packageName }.filter { it != selfPkg }
            if (targets.isEmpty()) return@setOnClickListener
            binding.btnForceStopAll.isEnabled = false
            (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_stopping_apps)
            viewLifecycleOwner.lifecycleScope.launch {
                try {
                    val res = killer.realForceStopPackages(targets, allowSeamlessOverlay = true)
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        if (res.needsAccessibilityPermission) {
                            promptAccessibilityPermission()
                        } else {
                            if (res.stoppedCount > 0 || res.blockedPackages.isEmpty()) {
                                Toast.makeText(requireContext(), R.string.perf_ram_cleaned, Toast.LENGTH_SHORT).show()
                            } else {
                                val firstPkg = res.blockedPackages.first()
                                val firstLabel = try {
                                    val pm = requireContext().packageManager
                                    pm.getApplicationLabel(pm.getApplicationInfo(firstPkg, 0)).toString()
                                } catch (_: Throwable) {
                                    firstPkg
                                }
                                Toast.makeText(
                                    requireContext(),
                                    getString(R.string.apps_system_blocked_toast, firstLabel),
                                    Toast.LENGTH_SHORT
                                ).show()
                            }
                            reloadApps()
                        }
                    }
                } finally {
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        binding.btnForceStopAll.isEnabled = true
                    }
                }
            }
        }

        binding.etSearchApps.setOnEditorActionListener { v, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_SEARCH || actionId == EditorInfo.IME_ACTION_DONE) {
                v.clearFocus()
                val imm = requireContext().getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
                imm?.hideSoftInputFromWindow(v.windowToken, 0)
                true
            } else {
                false
            }
        }

        binding.etSearchApps.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {
                searchQuery = s?.toString().orEmpty().trim()
                applyFilter()
            }
            override fun afterTextChanged(s: Editable?) = Unit
        })

        reloadApps()
    }

    override fun onResume() {
        super.onResume()
        reloadApps()
    }

    override fun onDestroyView() {
        super.onDestroyView()
        iconCache.evictAll()
        _binding = null
    }

    private fun promptAccessibilityPermission() {
        if (!isAdded) return
        MaterialAlertDialogBuilder(requireContext())
            .setTitle(R.string.acc_perm_needed_title)
            .setMessage(R.string.acc_perm_needed_msg)
            .setNegativeButton(R.string.apps_btn_cancel, null)
            .setPositiveButton(R.string.apps_btn_confirm) { _, _ ->
                prefs.autoForceStopEnabled = true
                try {
                    startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                } catch (_: Throwable) {
                }
            }
            .show()
    }

    private fun reloadApps() {
        viewLifecycleOwner.lifecycleScope.launch {
            val (running, installed) = withContext(Dispatchers.IO) {
                engine.loadRunningProcesses() to engine.loadInstalledApps()
            }
            runningApps = running
            allInstalledApps = installed
            if (_binding != null) {
                applyFilter()
            }
        }
    }

    private fun applyFilter() {
        val q = searchQuery.lowercase()
        val source = if (selectedCategory == AppCategory.RUNNING) runningApps else allInstalledApps
        val filtered = source.filter { item ->
            item.category == selectedCategory &&
                (q.isEmpty() || item.label.lowercase().contains(q) || item.packageName.lowercase().contains(q))
        }
        val selfPkg = requireContext().packageName
        val hasOtherRunning = runningApps.any { it.packageName != selfPkg }
        binding.btnForceStopAll.visibility =
            if (selectedCategory == AppCategory.RUNNING && hasOtherRunning) View.VISIBLE else View.GONE
        binding.tvAppCount.text = getString(R.string.apps_count_label, filtered.size)
        adapter.submit(filtered)
    }

    private fun onAppActionClicked(item: ManagedAppItem) {
        if (item.isProtected) {
            Toast.makeText(requireContext(), getString(R.string.apps_protected_toast, item.label), Toast.LENGTH_SHORT).show()
            return
        }

        if (item.category == AppCategory.RUNNING) {
            if (item.packageName == requireContext().packageName) {
                safelyShutdownParrotBoost()
                return
            }
            (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_stopping_apps)
            viewLifecycleOwner.lifecycleScope.launch {
                try {
                    val res = killer.realForceStopPackages(listOf(item.packageName), allowSeamlessOverlay = true)
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        when {
                            res.needsAccessibilityPermission -> promptAccessibilityPermission()
                            item.packageName in res.blockedPackages -> {
                                Toast.makeText(
                                    requireContext(),
                                    getString(R.string.apps_system_blocked_toast, item.label),
                                    Toast.LENGTH_SHORT
                                ).show()
                                reloadApps()
                            }
                            else -> reloadApps()
                        }
                    }
                } finally {
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                }
            }
            return
        }

        if (item.isSystemApp) {
            (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_updating_app)
            viewLifecycleOwner.lifecycleScope.launch {
                try {
                    val result = killer.realSetSystemAppEnabled(item.packageName, enable = item.isSystemDisabled)
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        when (result) {
                            ToggleAppResult.NEEDS_PERMISSION -> promptAccessibilityPermission()
                            ToggleAppResult.FALLBACK_FORCE_STOPPED -> {
                                Toast.makeText(
                                    requireContext(),
                                    getString(R.string.apps_fallback_stopped_toast, item.label),
                                    Toast.LENGTH_SHORT
                                ).show()
                                reloadApps()
                            }
                            ToggleAppResult.BLOCKED_BY_SYSTEM -> {
                                Toast.makeText(
                                    requireContext(),
                                    getString(R.string.apps_system_blocked_toast, item.label),
                                    Toast.LENGTH_SHORT
                                ).show()
                                reloadApps()
                            }
                            ToggleAppResult.SUCCESS -> reloadApps()
                        }
                    }
                } finally {
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                }
            }
            return
        }

        try {
            val intent = Intent(Intent.ACTION_DELETE, Uri.parse("package:${item.packageName}")).apply {
                putExtra(Intent.EXTRA_RETURN_RESULT, true)
            }
            appActionLauncher.launch(intent)
        } catch (_: Throwable) {
            engine.uninstallUserApp(item)
        }
    }

    private fun safelyShutdownParrotBoost() {
        val appCtx = requireContext().applicationContext
        prefs.isBoostActive = false
        prefs.perfModeEnabled = false
        GameModeForegroundService.stop(appCtx)
        GameEnvironmentController(appCtx, prefs).restoreAll()
        activity?.finishAndRemoveTask()
        binding.root.postDelayed({
            Process.killProcess(Process.myPid())
        }, 150L)
    }

    private class AppsAdapter(
        private val scope: CoroutineScope,
        private val iconCache: LruCache<String, Drawable>,
        private val appContext: Context,
        private val sizeFormatter: (Long) -> String,
        private val onActionClick: (ManagedAppItem) -> Unit,
        private val onProtectedClick: (ManagedAppItem) -> Unit
    ) : RecyclerView.Adapter<AppsAdapter.VH>() {

        private val items = mutableListOf<ManagedAppItem>()

        fun submit(list: List<ManagedAppItem>) {
            items.clear()
            items.addAll(list)
            notifyDataSetChanged()
        }

        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
            val b = ItemAppRowBinding.inflate(LayoutInflater.from(parent.context), parent, false)
            return VH(b)
        }

        override fun onBindViewHolder(holder: VH, position: Int) {
            val item = items[position]
            holder.b.root.alpha = if (item.isSystemDisabled) 0.55f else 1.0f
            holder.b.tvAppName.text = item.label
            holder.b.tvAppPackage.text = if (item.category == AppCategory.RUNNING) {
                String.format(Locale.US, "RAM: %d MB · CPU: %.1f%%", item.ramMb, item.cpuPercent)
            } else {
                "${item.packageName} · ${sizeFormatter(item.sizeBytes)}"
            }

            holder.b.ivAppIcon.tag = item.packageName
            val cached = iconCache.get(item.packageName)
            if (cached != null) {
                holder.b.ivAppIcon.setImageDrawable(cached)
            } else {
                holder.b.ivAppIcon.setImageDrawable(null)
                scope.launch {
                    val loaded = withContext(Dispatchers.IO) {
                        try {
                            appContext.packageManager.getApplicationIcon(item.packageName)
                        } catch (_: Throwable) {
                            null
                        }
                    }
                    if (loaded != null) {
                        iconCache.put(item.packageName, loaded)
                        if (holder.b.ivAppIcon.tag == item.packageName) {
                            holder.b.ivAppIcon.setImageDrawable(loaded)
                        }
                    }
                }
            }

            if (item.isProtected) {
                holder.b.tvProtectedBadge.visibility = View.VISIBLE
                holder.b.btnAppAction.visibility = View.GONE
                holder.b.root.setOnClickListener { onProtectedClick(item) }
            } else {
                holder.b.tvProtectedBadge.visibility = View.GONE
                holder.b.btnAppAction.visibility = View.VISIBLE
                holder.b.btnAppAction.setText(
                    when {
                        item.category == AppCategory.RUNNING -> R.string.apps_btn_force_stop
                        item.isSystemApp && item.isSystemDisabled -> R.string.apps_btn_enable_app
                        item.isSystemApp -> R.string.apps_btn_disable
                        else -> R.string.apps_btn_uninstall
                    }
                )
                holder.b.btnAppAction.setOnClickListener { onActionClick(item) }
                holder.b.root.setOnClickListener(null)
            }
        }

        override fun getItemCount(): Int = items.size

        class VH(val b: ItemAppRowBinding) : RecyclerView.ViewHolder(b.root)
    }
}
