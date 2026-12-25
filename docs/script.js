(function () {
  var root = document.documentElement;
  var themeBtn = document.getElementById("themeToggle");
  var iconSun = document.getElementById("iconSun");
  var iconMoon = document.getElementById("iconMoon");
  var langBtn = document.getElementById("langToggle");
  var logoSoundBtn = document.getElementById("logoSoundBtn");

  function applyTheme(theme) {
    var next = theme === "light" ? "light" : "dark";
    root.setAttribute("data-theme", next);
    if (iconSun && iconMoon) {
      iconSun.style.display = next === "dark" ? "block" : "none";
      iconMoon.style.display = next === "light" ? "block" : "none";
    }
    try { localStorage.setItem("pb_theme", next); } catch (_) {}
  }

  var savedTheme = null;
  try { savedTheme = localStorage.getItem("pb_theme"); } catch (_) {}
  if (!savedTheme && window.matchMedia && window.matchMedia("(prefers-color-scheme: light)").matches) {
    savedTheme = "light";
  }
  applyTheme(savedTheme || "dark");

  if (themeBtn) {
    themeBtn.addEventListener("click", function () {
      var cur = root.getAttribute("data-theme") === "light" ? "dark" : "light";
      applyTheme(cur);
    });
  }

  function applyLang(lang) {
    var code = lang === "pl" ? "pl" : "en";
    root.setAttribute("lang", code);
    if (langBtn) langBtn.textContent = code.toUpperCase();
    var nodes = document.querySelectorAll("[data-en][data-pl]");
    for (var i = 0; i < nodes.length; i++) {
      nodes[i].textContent = nodes[i].getAttribute("data-" + code);
    }
    try { localStorage.setItem("pb_lang", code); } catch (_) {}
  }

  var savedLang = null;
  try { savedLang = localStorage.getItem("pb_lang"); } catch (_) {}
  applyLang(savedLang || "en");

  if (langBtn) {
    langBtn.addEventListener("click", function () {
      var next = root.getAttribute("lang") === "pl" ? "en" : "pl";
      applyLang(next);
    });
  }

  if (logoSoundBtn) {
    logoSoundBtn.addEventListener("click", function () {
      try {
        var audio = new Audio("assets/parrot.mp3");
        audio.volume = 0.5;
        audio.play().catch(function () {});
      } catch (_) {}
    });
  }
})();
