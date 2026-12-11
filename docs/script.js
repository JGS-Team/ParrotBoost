(function () {
  const root = document.documentElement;
  const themeBtn = document.getElementById("themeToggle");
  const langBtn = document.getElementById("langToggle");
  const previewImg = document.getElementById("showcaseImage");
  const previewTabs = document.querySelectorAll(".showcase-tab");

  const previewSources = {
    light: "assets/dashboard-light.png",
    dark: "assets/dashboard-dark.png",
    active: "assets/dashboard-active.png"
  };

  let manualPreviewChoice = false;

  function setPreview(mode) {
    if (!previewImg || !previewSources[mode]) return;
    previewImg.src = previewSources[mode];
    previewTabs.forEach((btn) => {
      btn.classList.toggle("active", btn.dataset.preview === mode);
    });
  }

  function applyTheme(theme, syncPreview) {
    root.setAttribute("data-theme", theme);
    try {
      localStorage.setItem("pb-theme", theme);
    } catch (_) {}
    if (syncPreview && !manualPreviewChoice) {
      setPreview(theme === "light" ? "light" : "dark");
    }
    const sun = document.getElementById("iconSun");
    const moon = document.getElementById("iconMoon");
    if (sun && moon) {
      sun.style.display = theme === "dark" ? "block" : "none";
      moon.style.display = theme === "light" ? "block" : "none";
    }
  }

  const savedTheme = (function () {
    try {
      return localStorage.getItem("pb-theme");
    } catch (_) {
      return null;
    }
  })();

  applyTheme(savedTheme === "light" ? "light" : "dark", true);

  if (themeBtn) {
    themeBtn.addEventListener("click", () => {
      const next = root.getAttribute("data-theme") === "light" ? "dark" : "light";
      applyTheme(next, true);
    });
  }

  previewTabs.forEach((btn) => {
    btn.addEventListener("click", () => {
      manualPreviewChoice = true;
      setPreview(btn.dataset.preview);
    });
  });

  // Bilingual EN / PL switch
  function applyLang(lang) {
    root.setAttribute("lang", lang);
    if (langBtn) langBtn.textContent = lang.toUpperCase();
    document.querySelectorAll("[data-en][data-pl]").forEach((el) => {
      el.textContent = lang === "pl" ? el.getAttribute("data-pl") : el.getAttribute("data-en");
    });
    try {
      localStorage.setItem("pb-lang", lang);
    } catch (_) {}
  }

  const savedLang = (function () {
    try {
      return localStorage.getItem("pb-lang-v315en");
    } catch (_) {
      return null;
    }
  })();

  applyLang(savedLang === "pl" ? "pl" : "en");

  if (langBtn) {
    langBtn.addEventListener("click", () => {
      const next = root.getAttribute("lang") === "pl" ? "en" : "pl";
      applyLang(next);
      try {
        localStorage.setItem("pb-lang-v315en", next);
      } catch (_) {}
    });
  }

  // Copy buttons (macOS code windows + SHA-256 chip) with file:// fallback
  function writeClipboard(text) {
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text);
    }
    return new Promise((resolve, reject) => {
      try {
        const ta = document.createElement("textarea");
        ta.value = text;
        ta.style.position = "fixed";
        ta.style.opacity = "0";
        document.body.appendChild(ta);
        ta.select();
        document.execCommand("copy");
        document.body.removeChild(ta);
        resolve();
      } catch (err) {
        reject(err);
      }
    });
  }

  function copyTextWithFeedback(button, text, doneLabel) {
    writeClipboard(text).then(() => {
      const labelEl = button.querySelector(".copy-label");
      const original = labelEl ? labelEl.textContent : "";
      button.classList.add("copied");
      if (labelEl) labelEl.textContent = doneLabel || "Copied";
      setTimeout(() => {
        button.classList.remove("copied");
        if (labelEl) labelEl.textContent = original;
      }, 1700);
    }).catch(() => {});
  }

  document.querySelectorAll(".mac-copy").forEach((btn) => {
    btn.addEventListener("click", () => {
      const targetId = btn.getAttribute("data-copy-target");
      const target = targetId ? document.getElementById(targetId) : null;
      if (!target) return;
      const raw = target.getAttribute("data-raw") || target.innerText;
      const isPl = root.getAttribute("lang") === "pl";
      copyTextWithFeedback(btn, raw.trim(), isPl ? "Skopiowano" : "Copied");
    });
  });

  const shaChip = document.getElementById("shaCopyBtn");
  if (shaChip) {
    shaChip.addEventListener("click", () => {
      const sha = shaChip.getAttribute("data-sha") || "";
      const isPl = root.getAttribute("lang") === "pl";
      copyTextWithFeedback(shaChip, sha, isPl ? "Skopiowano SHA-256" : "SHA-256 copied");
    });
  }
})();

function playsound() {
  const audio = new Audio("assets/parrot.mp3");
  audio.play();
  audio.volume = 0.5;
  audio.loop = false;
}
