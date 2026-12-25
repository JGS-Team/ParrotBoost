package com.jgsteam.parrotboost.ui.settings

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.Settings
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.os.LocaleListCompat
import androidx.fragment.app.Fragment
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.FragmentSettingsBinding
import com.jgsteam.parrotboost.engine.ForceStopAccessibilityService
import com.jgsteam.parrotboost.gamemode.GameModeForegroundService
import java.util.Locale

class SettingsFragment : Fragment() {

    private var _binding: FragmentSettingsBinding? = null
    private val binding get() = _binding!!

    private lateinit var prefs: PrefsManager
    private var suppressSwitchCallbacks = false

    private data class LangOption(val tag: String, val label: String)

    private val languages = listOf(
        LangOption("pl", "Polski"),
        LangOption("en", "English"),
        LangOption("nb", "Norsk"),
        LangOption("de", "Deutsch"),
        LangOption("fr", "Français"),
        LangOption("ja", "日本語"),
        LangOption("zh-CN", "简体中文")
    )

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentSettingsBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        prefs = PrefsManager(requireContext())

        setupThemeSelector()
        setupLanguageSelector()
        setupEngineSwitch()
        setupPcSyncEntry()
        setupAboutLink()
        refreshStatuses()
    }

    override fun onResume() {
        super.onResume()
        refreshStatuses()
    }

    override fun onDestroyView() {
        super.onDestroyView()
        _binding = null
    }

    private fun setupThemeSelector() {
        val checkedBtnId = when (prefs.themeMode) {
            AppCompatDelegate.MODE_NIGHT_NO -> R.id.btnThemeLight
            AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM -> R.id.btnThemeSystem
            else -> R.id.btnThemeDark
        }
        binding.toggleThemeGroup.check(checkedBtnId)

        binding.toggleThemeGroup.addOnButtonCheckedListener { _, checkedId, isChecked ->
            if (!isChecked) return@addOnButtonCheckedListener
            val targetMode = when (checkedId) {
                R.id.btnThemeLight -> AppCompatDelegate.MODE_NIGHT_NO
                R.id.btnThemeSystem -> AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM
                else -> AppCompatDelegate.MODE_NIGHT_YES
            }
            if (prefs.themeMode != targetMode) {
                prefs.themeMode = targetMode
                AppCompatDelegate.setDefaultNightMode(targetMode)
            }
        }
    }

    private fun resolveActiveLanguageIndex(): Int {
        val saved = prefs.languageTag
        val activeTag = if (saved.isNotBlank()) {
            saved
        } else {
            val appLocales = AppCompatDelegate.getApplicationLocales()
            if (!appLocales.isEmpty) appLocales.toLanguageTags() else Locale.getDefault().toLanguageTag()
        }
        val lower = activeTag.lowercase(Locale.US)
        val idx = languages.indexOfFirst { opt ->
            val t = opt.tag.lowercase(Locale.US)
            lower == t || lower.startsWith("$t-") || (t == "nb" && lower.startsWith("no"))
        }
        return if (idx >= 0) idx else 1
    }

    private fun setupLanguageSelector() {
        val curIdx = resolveActiveLanguageIndex()
        binding.btnLanguageSelect.text = languages[curIdx].label

        val openLangPicker = View.OnClickListener {
            val selected = resolveActiveLanguageIndex()
            val labels = languages.map { it.label }.toTypedArray()
            MaterialAlertDialogBuilder(requireContext())
                .setTitle(R.string.settings_language_label)
                .setSingleChoiceItems(labels, selected) { dialog, which ->
                    dialog.dismiss()
                    val chosen = languages[which]
                    prefs.languageTag = chosen.tag
                    GameModeForegroundService.refreshLiveNotification()
                    AppCompatDelegate.setApplicationLocales(
                        LocaleListCompat.forLanguageTags(chosen.tag)
                    )
                }
                .show()
        }
        binding.btnLanguageSelect.setOnClickListener(openLangPicker)
        binding.rowLanguage.setOnClickListener(openLangPicker)
    }

    private fun setupEngineSwitch() {
        binding.switchAutoForceStop.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            val ctx = requireContext()
            if (checked) {
                prefs.autoForceStopEnabled = true
                if (!ForceStopAccessibilityService.isEnabled(ctx)) {
                    try {
                        startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                    } catch (_: Throwable) {
                    }
                }
            } else {
                prefs.autoForceStopEnabled = false
                ForceStopAccessibilityService.instance?.requestDisableSelf()
            }
        }
    }

    private fun setupPcSyncEntry() {
        val openSync = View.OnClickListener {
            (activity as? MainActivity)?.openPcSyncScreen()
        }
        binding.cardOpenPcSync.setOnClickListener(openSync)
        binding.btnOpenPcSyncMode.setOnClickListener(openSync)
    }

    private fun setupAboutLink() {
        binding.cardAboutLink.setOnClickListener {
            try {
                val intent = Intent(Intent.ACTION_VIEW, Uri.parse("https://jgs-team.github.io/ParrotBoost/"))
                startActivity(intent)
            } catch (_: Throwable) {
            }
        }
    }

    private fun refreshStatuses() {
        if (_binding == null) return
        val ctx = requireContext()
        suppressSwitchCallbacks = true
        try {
            binding.switchAutoForceStop.isChecked =
                ForceStopAccessibilityService.isEnabled(ctx) && prefs.autoForceStopEnabled
            binding.btnLanguageSelect.text = languages[resolveActiveLanguageIndex()].label
        } finally {
            suppressSwitchCallbacks = false
        }
    }
}
