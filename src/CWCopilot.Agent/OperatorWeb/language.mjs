import { catalog } from "./catalog.mjs";

const languages = ["ru", "en", "de"];
const settingName = "cwcopilot-language";
let languageIndex = 0;

export function selectLanguage(choice, deviceLanguages = []) {
  const candidates = languages.includes(choice) ? [choice] : deviceLanguages;
  const selected = candidates.map(value => String(value).split("-")[0].toLowerCase())
    .find(value => languages.includes(value)) ?? "en";
  languageIndex = languages.indexOf(selected);
  return selected;
}

export function t(key, ...values) {
  const template = catalog[key][languageIndex];
  return values.length ? template.replace(/\{(\d+)\}/g, (original, index) => values[index] ?? original) : template;
}

export function bindPanelLanguage(onChange) {
  const picker = document.getElementById("panelLanguage");
  let choice = new URLSearchParams(location.search).get("lang");
  if (!languages.includes(choice)) {
    try { choice = localStorage.getItem(settingName); } catch { }
  }
  picker.value = languages.includes(choice) ? choice : "system";
  function apply() {
    document.documentElement.lang = selectLanguage(picker.value, navigator.languages ?? [navigator.language]);
    for (const element of document.querySelectorAll("[data-i18n]")) element.textContent = t(element.dataset.i18n);
    for (const attribute of ["placeholder", "aria-label", "title"]) {
      const marker = "data-i18n-" + attribute;
      for (const element of document.querySelectorAll("[" + marker + "]")) {
        element.setAttribute(attribute, t(element.getAttribute(marker)));
      }
    }
    onChange();
  }
  picker.addEventListener("change", () => {
    try { localStorage.setItem(settingName, picker.value); } catch { }
    apply();
  });
  window.addEventListener("languagechange", () => { if (picker.value === "system") apply(); });
  apply();
}
