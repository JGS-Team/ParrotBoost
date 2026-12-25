package com.jgsteam.parrotboost.data

import android.content.Context
import android.content.res.Configuration
import androidx.appcompat.app.AppCompatDelegate
import java.util.Locale

object LocaleHelper {

    fun wrapContext(context: Context): Context {
        val savedTag = PrefsManager(context).languageTag.ifBlank {
            val appLocales = AppCompatDelegate.getApplicationLocales()
            if (!appLocales.isEmpty) appLocales.toLanguageTags() else ""
        }
        if (savedTag.isBlank()) return context

        val locale = Locale.forLanguageTag(savedTag)
        val config = Configuration(context.resources.configuration)
        config.setLocale(locale)
        return context.createConfigurationContext(config)
    }
}
