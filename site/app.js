"use strict";

// Skyline Shell website. No cookies, no trackers; the chosen language is remembered in localStorage only.
// Motion (tilt, reveal, ticking clock) is skipped when the visitor prefers reduced motion.

document.documentElement.classList.add("js");

const STRINGS = {
  ru: {
    "skip": "Перейти к содержимому",
    "nav.features": "Возможности", "nav.faq": "Вопросы", "nav.changelog": "Изменения", "nav.download": "Скачать",
    "hero.kicker": "Бесплатно · Открытый код · Windows 11",
    "hero.title": "Спокойная строка меню и док для Windows",
    "hero.lead": "Skyline Shell добавляет в Windows 11 строку меню в духе macOS, док, значки трея, Пункт управления и уведомления. Бесплатно, с открытым кодом и экономно к памяти.",
    "hero.download": "Скачать для Windows", "hero.source": "Исходный код",
    "hero.note": "Windows 11 или Windows 10 (2004+), 64-бит. Ставится только для вашего пользователя, без прав администратора.",
    "release.latest": "Последняя версия:", "release.sha": "SHA-256 установщика", "release.github": "смотрите на GitHub",
    "copy": "Копировать", "copied": "Скопировано",
    "mock.from": "Анна", "mock.msg": "Встречаемся в 7?",
    "stat.ram": "МБ памяти", "stat.cpu": "нагрузка в простое", "stat.trackers": "трекеров и рекламы", "stat.license": "открытая лицензия",
    "features.title": "Всё на своих местах",
    "f.bar.t": "Строка меню", "f.bar.d": "Настоящие меню активного приложения, быстрый запуск, поиск, язык клавиатуры и часы с календарём — всегда сверху.",
    "f.dock.t": "Док", "f.dock.d": "Закреплённые и запущенные приложения с увеличением и превью окон. Может заменить панель задач и следует за её закреплёнными значками.",
    "f.tray.t": "Значки трея", "f.tray.d": "Значки всех приложений из трея — в строке меню, с привычными меню по правому щелчку.",
    "f.cc.t": "Пункт управления", "f.cc.d": "Wi-Fi, Bluetooth, звук, яркость, ночной свет, тёмная тема, «Не беспокоить» и другое. Открывается по Win+A.",
    "f.theme.t": "Светлая и тёмная тема", "f.theme.d": "Как в Windows или на ваш выбор, с настраиваемыми размытием и прозрачностью. Полноэкранные видео и игры получают весь экран.",
    "f.ram.t": "Мало памяти", "f.ram.d": "Около 40 МБ памяти и почти ноль нагрузки на процессор в простое. Всё работает по событиям, ничего не опрашивается в фоне.",
    "shots.title": "Как это выглядит",
    "show.cc": "Переключатели, ползунки и музыка в одной стеклянной панели.",
    "show.notif.t": "Уведомления", "show.notif": "Сообщения из всех приложений — спокойными баннерами справа вверху.",
    "show.dock": "Приложения увеличиваются, когда вы ведёте над ними курсор.",
    "faq.title": "Вопросы",
    "faq.smartscreen.q": "Windows SmartScreen предупреждает об установщике. Это безопасно?",
    "faq.smartscreen.a": "Установщик пока не подписан цифровой подписью, поэтому SmartScreen его не знает. Нажмите «Подробнее», затем «Выполнить в любом случае». Файл можно сверить с SHA-256 выше, а исходный код открыт на GitHub.",
    "faq.quit.q": "Как закрыть Skyline Shell?",
    "faq.quit.a": "Щёлкните правой кнопкой по пустому месту строки меню и выберите «Quit Skyline Shell». Панель задач и значки трея Windows сразу вернутся.",
    "faq.restore.q": "Как вернуть классическую панель задач Windows?",
    "faq.restore.a": "Preferences → General → «Restore classic Windows look and quit» или ярлык в меню «Пуск» «Skyline Shell - Вернуть классический вид Windows». Из командной строки: SkylineShell.exe --restore-all. Если приложение будет аварийно закрыто, небольшой сторожевой процесс сам вернёт панель задач.",
    "faq.uninstall.q": "Как удалить программу?",
    "faq.uninstall.a": "Параметры → Приложения → Установленные приложения → Skyline Shell → Удалить. Панель задач, значки трея и курсоры вернутся, настройки будут удалены.",
    "faq.windows.q": "Работает ли на Windows 10?",
    "faq.windows.a": "Программа сделана для Windows 11 и также работает на Windows 10 версии 2004 и новее (64-бит). Некоторые эффекты, например скруглённые углы, на Windows 10 выглядят проще.",
    "privacy.title": "Конфиденциальность",
    "privacy.text": "Без телеметрии, аналитики и учётной записи. Единственный сетевой запрос — проверка обновлений: раз в день Skyline Shell скачивает с этого сайта небольшой подписанный файл (latest.json). Её можно выключить в Preferences → General → Updates. На этом сайте нет трекеров и cookie.",
    "req.title": "Системные требования",
    "req.os": "Windows 11 или Windows 10 версии 2004 и новее, 64-бит", "req.ram": "Около 40 МБ памяти во время работы",
    "req.disk": "Около 180 МБ на диске", "req.admin": "Права администратора не нужны",
    "changelog.title": "Изменения", "changelog.link": "Список изменений на GitHub",
    "cta.title": "Попробуйте Skyline Shell", "cta.text": "Бесплатно, 62 МБ, и один щелчок, чтобы вернуть классический вид Windows.",
    "footer.license": "Бесплатно и с открытым кодом по лицензии MIT.",
    "footer.tm": "Skyline Shell — независимый проект, не связанный с Apple или Microsoft. macOS — товарный знак Apple Inc.; Windows — товарный знак Microsoft Corporation.",
  },
  uk: {
    "skip": "Перейти до вмісту",
    "nav.features": "Можливості", "nav.faq": "Питання", "nav.changelog": "Зміни", "nav.download": "Завантажити",
    "hero.kicker": "Безкоштовно · Відкритий код · Windows 11",
    "hero.title": "Спокійний рядок меню та док для Windows",
    "hero.lead": "Skyline Shell додає у Windows 11 рядок меню в дусі macOS, док, значки трею, Пункт керування та сповіщення. Безкоштовно, з відкритим кодом і ощадливо до пам'яті.",
    "hero.download": "Завантажити для Windows", "hero.source": "Вихідний код",
    "hero.note": "Windows 11 або Windows 10 (2004+), 64-біт. Встановлюється лише для вашого користувача, без прав адміністратора.",
    "release.latest": "Остання версія:", "release.sha": "SHA-256 інсталятора", "release.github": "дивіться на GitHub",
    "copy": "Копіювати", "copied": "Скопійовано",
    "mock.from": "Анна", "mock.msg": "Зустрічаємося о 7?",
    "stat.ram": "МБ пам'яті", "stat.cpu": "навантаження в простої", "stat.trackers": "трекерів і реклами", "stat.license": "відкрита ліцензія",
    "features.title": "Усе на своїх місцях",
    "f.bar.t": "Рядок меню", "f.bar.d": "Справжні меню активного застосунку, швидкий запуск, пошук, мова клавіатури та годинник із календарем — завжди вгорі.",
    "f.dock.t": "Док", "f.dock.d": "Закріплені й запущені застосунки зі збільшенням і превʼю вікон. Може замінити панель завдань і слідує за її закріпленими значками.",
    "f.tray.t": "Значки трею", "f.tray.d": "Значки всіх застосунків із трею — у рядку меню, зі звичними меню за правим кліком.",
    "f.cc.t": "Пункт керування", "f.cc.d": "Wi-Fi, Bluetooth, звук, яскравість, нічне світло, темна тема, «Не турбувати» та інше. Відкривається через Win+A.",
    "f.theme.t": "Світла й темна тема", "f.theme.d": "Як у Windows або на ваш вибір, із розмиттям і прозорістю, які можна налаштувати. Повноекранні відео та ігри отримують увесь екран.",
    "f.ram.t": "Мало пам'яті", "f.ram.d": "Близько 40 МБ пам'яті й майже нуль навантаження на процесор у простої. Усе працює за подіями, нічого не опитується у фоні.",
    "shots.title": "Як це виглядає",
    "show.cc": "Перемикачі, повзунки й музика в одній скляній панелі.",
    "show.notif.t": "Сповіщення", "show.notif": "Повідомлення з усіх застосунків — спокійними банерами праворуч угорі.",
    "show.dock": "Застосунки збільшуються, коли ви ведете над ними курсор.",
    "faq.title": "Питання",
    "faq.smartscreen.q": "Windows SmartScreen попереджає про інсталятор. Це безпечно?",
    "faq.smartscreen.a": "Інсталятор поки не підписаний цифровим підписом, тому SmartScreen його не знає. Натисніть «Докладніше», потім «Усе одно запустити». Файл можна звірити з SHA-256 вище, а вихідний код відкритий на GitHub.",
    "faq.quit.q": "Як закрити Skyline Shell?",
    "faq.quit.a": "Клацніть правою кнопкою по порожньому місцю рядка меню й виберіть «Quit Skyline Shell». Панель завдань і значки трею Windows одразу повернуться.",
    "faq.restore.q": "Як повернути класичну панель завдань Windows?",
    "faq.restore.a": "Preferences → General → «Restore classic Windows look and quit» або ярлик у меню «Пуск» «Skyline Shell - Повернути класичний вигляд Windows». З командного рядка: SkylineShell.exe --restore-all. Якщо застосунок аварійно закриється, невеликий сторожовий процес сам поверне панель завдань.",
    "faq.uninstall.q": "Як видалити програму?",
    "faq.uninstall.a": "Параметри → Застосунки → Інстальовані застосунки → Skyline Shell → Видалити. Панель завдань, значки трею й курсори повернуться, налаштування буде видалено.",
    "faq.windows.q": "Чи працює на Windows 10?",
    "faq.windows.a": "Програму зроблено для Windows 11, і вона також працює на Windows 10 версії 2004 і новіше (64-біт). Деякі ефекти, наприклад заокруглені кути, на Windows 10 виглядають простіше.",
    "privacy.title": "Конфіденційність",
    "privacy.text": "Без телеметрії, аналітики й облікового запису. Єдиний мережевий запит — перевірка оновлень: раз на день Skyline Shell завантажує з цього сайту невеликий підписаний файл (latest.json). Її можна вимкнути в Preferences → General → Updates. На цьому сайті немає трекерів і cookie.",
    "req.title": "Системні вимоги",
    "req.os": "Windows 11 або Windows 10 версії 2004 і новіше, 64-біт", "req.ram": "Близько 40 МБ пам'яті під час роботи",
    "req.disk": "Близько 180 МБ на диску", "req.admin": "Права адміністратора не потрібні",
    "changelog.title": "Зміни", "changelog.link": "Список змін на GitHub",
    "cta.title": "Спробуйте Skyline Shell", "cta.text": "Безкоштовно, 62 МБ, і один клік, щоб повернути класичний вигляд Windows.",
    "footer.license": "Безкоштовно та з відкритим кодом за ліцензією MIT.",
    "footer.tm": "Skyline Shell — незалежний проєкт, не пов'язаний з Apple чи Microsoft. macOS — торговельна марка Apple Inc.; Windows — торговельна марка Microsoft Corporation.",
  },
};

const LANGS = ["en", "ru", "uk"];
const STORAGE_KEY = "skyline-shell-lang";
const english = { "release.github": "see GitHub Releases", "copied": "Copied" };
const reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
let currentLang = "en";

// ---------------- language ----------------

function remember(lang) {
  try { localStorage.setItem(STORAGE_KEY, lang); } catch { /* private mode: just not remembered */ }
}

function pickLanguage() {
  try {
    const saved = localStorage.getItem(STORAGE_KEY);
    if (LANGS.includes(saved)) return saved;
  } catch { /* ignore */ }
  for (const tag of navigator.languages || [navigator.language || "en"]) {
    const code = String(tag).toLowerCase().split("-")[0];
    if (LANGS.includes(code)) return code;
  }
  return "en";
}

function t(key, lang = currentLang) {
  return (lang !== "en" && STRINGS[lang] && STRINGS[lang][key]) || english[key] || "";
}

/** Puts the white pill under the chosen language; animated unless this is the first placement. */
function moveThumb(animate) {
  const group = document.getElementById("lang");
  const thumb = group.querySelector(".thumb");
  const active = group.querySelector('button[aria-pressed="true"]');
  if (!thumb || !active) return;
  thumb.classList.toggle("instant", !animate || reduceMotion);
  thumb.style.width = `${active.offsetWidth}px`;
  thumb.style.transform = `translateX(${active.offsetLeft}px)`;
}

const isOnScreen = (el) => {
  const r = el.getBoundingClientRect();
  return r.width > 0 && r.bottom > 0 && r.top < innerHeight && !el.closest(".reveal:not(.in)") && !el.closest("details:not([open]) > :not(summary)");
};

let switching = null;

/**
 * Changes the language with a soft dissolve: only the texts that change and are on screen blur and fade out in a quick
 * top-to-bottom ripple, the words swap, and they fade back in sharp. Everything else stays still.
 */
async function switchLanguage(lang) {
  if (lang === currentLang) return;
  remember(lang);
  for (const button of document.querySelectorAll("#lang button")) button.setAttribute("aria-pressed", String(button.dataset.lang === lang));
  moveThumb(true);
  if (reduceMotion || !Element.prototype.animate) {
    applyLanguage(lang);
    return;
  }
  const token = (switching = {});
  const changing = [...document.querySelectorAll("[data-i18n]")]
    .filter((el) => el.textContent.trim() !== t(el.dataset.i18n, lang) && isOnScreen(el))
    .sort((a, b) => a.getBoundingClientRect().top - b.getBoundingClientRect().top);
  const step = (i) => Math.min(i, 12) * 14;
  const outs = changing.map((el, i) => el.animate(
    { opacity: [1, 0], filter: ["blur(0px)", "blur(6px)"] },
    { duration: 190, delay: step(i), easing: "cubic-bezier(0.4, 0, 1, 1)", fill: "forwards" }));
  // Never wait on the animation alone: in a background tab (or without rendering) it may not progress.
  await Promise.race([Promise.allSettled(outs.map((a) => a.finished)), new Promise((r) => setTimeout(r, 600))]);
  if (token !== switching) { outs.forEach((a) => a.cancel()); return; } // a newer click took over
  applyLanguage(lang);
  for (const [i, el] of changing.entries()) {
    el.animate(
      { opacity: [0, 1], filter: ["blur(6px)", "blur(0px)"] },
      { duration: 420, delay: step(i), easing: "cubic-bezier(0.22, 1, 0.36, 1)", fill: "backwards" });
  }
  outs.forEach((a) => a.cancel());
}

function applyLanguage(lang) {
  currentLang = lang;
  document.documentElement.lang = lang;
  for (const el of document.querySelectorAll("[data-i18n]")) {
    const key = el.dataset.i18n;
    if (!(key in english)) english[key] = el.textContent.trim();
    el.textContent = t(key, lang);
  }
  for (const button of document.querySelectorAll("#lang button")) {
    button.setAttribute("aria-pressed", String(button.dataset.lang === lang));
  }
  showRelease();
}

// ---------------- latest release (same signed latest.json the app checks; payload = base64 JSON) ----------------

let release = null;

async function loadRelease() {
  try {
    const response = await fetch("latest.json", { cache: "no-cache" });
    if (!response.ok) throw new Error(String(response.status));
    const manifest = await response.json();
    const bytes = Uint8Array.from(atob(manifest.payload), (c) => c.charCodeAt(0));
    const data = JSON.parse(new TextDecoder().decode(bytes));
    if (/^https:\/\/github\.com\/when-dev\/skyline-shell\/releases\//.test(data.url) && /^[0-9a-f]{64}$/i.test(data.sha256)) release = data;
  } catch {
    release = null;
  }
  showRelease();
}

function showRelease() {
  const version = document.getElementById("version");
  if (!version) return;
  const meta = document.getElementById("release-meta");
  const notes = document.getElementById("release-notes");
  const checksum = document.getElementById("checksum");
  if (!release) {
    version.textContent = t("release.github");
    meta.textContent = "";
    notes.hidden = true;
    checksum.hidden = true;
    return;
  }
  version.textContent = release.version;
  meta.textContent = ` · ${release.date} · ${(release.size / 1048576).toFixed(1)} MB`;
  for (const link of document.querySelectorAll(".js-download")) link.href = release.url;
  document.getElementById("sha256").textContent = release.sha256;
  const text = (release.notes && (release.notes[currentLang] || release.notes.en)) || "";
  notes.textContent = text;
  notes.hidden = text.length === 0;
  checksum.hidden = false;
}

function setupCopy() {
  const button = document.getElementById("copy-sha");
  button.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(document.getElementById("sha256").textContent);
      button.textContent = t("copied");
      button.classList.add("done");
      setTimeout(() => { button.textContent = t("copy"); button.classList.remove("done"); }, 1600);
    } catch { /* clipboard blocked: the code stays selectable */ }
  });
}

// ---------------- changelog (CHANGELOG.md is copied next to this page by the Pages workflow) ----------------

function escapeHtml(text) {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}

function inline(text) {
  return escapeHtml(text)
    .replace(/`([^`]+)`/g, "<code>$1</code>")
    .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
    .replace(/\[([^\]]+)\]\((https:\/\/[^)\s]+)\)/g, '<a href="$2">$1</a>');
}

function renderChangelog(markdown) {
  const start = markdown.indexOf("\n## ");
  const lines = (start >= 0 ? markdown.slice(start + 1) : markdown).split(/\r?\n/);
  let html = "";
  let inList = false;
  let item = null;
  const flushItem = () => { if (item !== null) { html += `<li>${inline(item)}</li>`; item = null; } };
  const closeList = () => { flushItem(); if (inList) { html += "</ul>"; inList = false; } };
  for (const line of lines) {
    if (line.startsWith("## ")) {
      closeList();
      const title = line.slice(3).replace(/\[|\]/g, "");
      if (title.trim().toLowerCase() !== "unreleased") html += `<h3>${inline(title)}</h3>`;
    }
    else if (line.startsWith("### ")) { closeList(); html += `<h4>${inline(line.slice(4))}</h4>`; }
    else if (line.startsWith("- ")) { flushItem(); if (!inList) { html += "<ul>"; inList = true; } item = line.slice(2); }
    else if (/^\s+\S/.test(line) && item !== null) { item += " " + line.trim(); }
    else if (line.trim() === "") { closeList(); }
    else { closeList(); html += `<p>${inline(line)}</p>`; }
  }
  closeList();
  return html;
}

async function loadChangelog() {
  try {
    const response = await fetch("CHANGELOG.md", { cache: "no-cache" });
    if (!response.ok) return; // the static link to GitHub stays
    const html = renderChangelog(await response.text());
    if (html) document.getElementById("changelog-body").innerHTML = html;
  } catch { /* offline or opened from disk: keep the link */ }
}

// ---------------- motion ----------------

function setupReveal() {
  const items = document.querySelectorAll(".reveal");
  if (reduceMotion || !("IntersectionObserver" in window)) {
    items.forEach((el) => el.classList.add("in"));
    return;
  }
  // Siblings that appear together come in one after another.
  for (const el of items) {
    const siblings = [...el.parentElement.children].filter((c) => c.classList.contains("reveal"));
    el.style.setProperty("--d", `${Math.min(siblings.indexOf(el), 5) * 0.07}s`);
  }
  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      entry.target.classList.add("in");
      observer.unobserve(entry.target);
    }
  }, { rootMargin: "0px 0px -8% 0px", threshold: 0.12 });
  items.forEach((el) => observer.observe(el));
}

function setupNav() {
  const nav = document.getElementById("top-nav");
  const update = () => nav.classList.toggle("scrolled", window.scrollY > 8);
  update();
  window.addEventListener("scroll", update, { passive: true });
}

function setupClock() {
  const clock = document.getElementById("mock-clock");
  const tick = () => {
    const now = new Date();
    clock.textContent = `${String(now.getHours()).padStart(2, "0")}:${String(now.getMinutes()).padStart(2, "0")}`;
  };
  tick();
  if (!reduceMotion) setInterval(tick, 15000);
}

function setupTilt() {
  const device = document.getElementById("device");
  if (reduceMotion || !window.matchMedia("(hover: hover) and (pointer: fine)").matches) return;
  const stage = device.parentElement;
  let frame = 0;
  stage.addEventListener("pointermove", (e) => {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => {
      const r = stage.getBoundingClientRect();
      const x = (e.clientX - r.left) / r.width - 0.5;
      const y = (e.clientY - r.top) / r.height - 0.5;
      device.style.setProperty("--ry", `${(x * 8).toFixed(2)}deg`);
      device.style.setProperty("--rx", `${(-y * 6).toFixed(2)}deg`);
    });
  });
  stage.addEventListener("pointerleave", () => {
    device.style.setProperty("--ry", "0deg");
    device.style.setProperty("--rx", "0deg");
  });
}

function setupGlow() {
  if (!window.matchMedia("(hover: hover)").matches) return;
  for (const card of document.querySelectorAll(".glow")) {
    card.addEventListener("pointermove", (e) => {
      const r = card.getBoundingClientRect();
      card.style.setProperty("--mx", `${e.clientX - r.left}px`);
      card.style.setProperty("--my", `${e.clientY - r.top}px`);
    });
  }
}

document.addEventListener("DOMContentLoaded", () => {
  applyLanguage(pickLanguage());
  moveThumb(false);
  for (const button of document.querySelectorAll("#lang button")) {
    button.addEventListener("click", () => switchLanguage(button.dataset.lang));
  }
  window.addEventListener("resize", () => moveThumb(false), { passive: true });
  document.fonts?.ready.then(() => moveThumb(false));
  setupCopy();
  setupNav();
  setupReveal();
  setupClock();
  setupTilt();
  setupGlow();
  loadRelease();
  loadChangelog();
});
