(() => {
  "use strict";
  const $ = id => document.getElementById(id);
  const views = {
    overview: ["نمای کلی", "Overview"], scanner: ["اسکنر پورت", "Port Scanner"],
    proxies: ["مانیتور پروکسی", "Proxy Monitor"], results: ["نتایج اسکن", "Scan Results"],
    settings: ["تنظیمات", "Settings"]
  };
  const translations = {
    "نمای کلی":"Overview","اسکنر پورت":"Port Scanner","مانیتور پروکسی":"Proxy Monitor","نتایج اسکن":"Scan Results","تنظیمات":"Settings",
    "WORKSPACE":"WORKSPACE","PREFERENCES":"PREFERENCES","موتور Rust آماده است":"Rust engine ready",
    "سیستم آماده":"System ready","خوش آمدید":"Welcome","وضعیت شبکه، در یک نگاه.":"Your network at a glance.",
    "ابزارهای اسکن و پایش شبکه را از یک فضای کاری یکپارچه مدیریت کنید.":"Manage network scanning and monitoring from one workspace.",
    "کل اهداف بررسی‌شده":"Targets checked","در آخرین اجرای آزمایشی":"During the latest run",
    "پورت‌های باز":"Open ports","پروکسی‌های فعال":"Verified proxies","از ۵۷ پروکسی ثبت‌شده":"Verified proxy endpoints",
    "میانگین تأخیر":"Average latency","در آخرین پایش":"During the latest check",
    "شروع اسکن جدید":"Start a new scan","آدرس هدف":"Target address","محدوده پورت":"Ports",
    "روش اسکن":"Scan mode","شروع اسکن":"Start scan","تنظیمات پیشرفته":"Advanced settings",
    "فرمان اسکن مستقیماً به موتور Rust ارسال می‌شود.":"Scan commands are sent directly to the Rust engine.",
    "فعالیت‌های اخیر":"Recent activity","مشاهده همه":"View all",
    "پس از اجرای اسکن، رویدادهای واقعی در این بخش نمایش داده می‌شوند.":"Live events will appear here after a scan starts.",
    "آخرین نتایج پورت‌ها":"Latest port results","نمونه رابط کاربری":"UI preview",
    "مقصد":"Target","پورت":"Port","سرویس":"Service","زمان پاسخ":"Response time","وضعیت":"Status",
    "هنوز نتیجه‌ای دریافت نشده است؛ از بخش اسکنر، اسکن را شروع کنید.":"No results yet. Start a scan from the scanner page.",
    "پیکربندی اسکن":"Scan configuration","اتصال مستقیم به موتور":"Connected to scan engine",
    "اهداف (هر خط یک IP، دامنه، CIDR یا IP:Port)":"Targets (one IP, hostname, CIDR, or IP:Port per line)",
    "حالت اجرا":"Scan mode","اسکن هوشمند + بررسی پروکسی":"Smart scan + proxy verification",
    "فقط اسکن پورت":"Port scan only","فقط بررسی پروکسی":"Proxy verification only",
    "مانیتورینگ تکرارشونده":"Recurring monitor","هم‌زمانی پورت (۴ تا ۱۰۰۰)":"Port concurrency (4–1000)",
    "هم‌زمانی پروکسی (۴ تا ۴۰۰)":"Proxy concurrency (4–400)","فاصله مانیتورینگ (ثانیه)":"Monitor interval (seconds)",
    "تعداد دورها (۰ = نامحدود)":"Rounds (0 = unlimited)","Timeout پورت (ms)":"Port timeout (ms)",
    "Timeout پروکسی (ms)":"Proxy timeout (ms)","توقف":"Stop","آماده دریافت دستور":"Ready",
    "پورت‌های باز شناسایی‌شده":"Discovered open ports","هنوز نتیجه‌ای دریافت نشده است.":"No results received yet.",
    "پروکسی‌های تأییدشده":"Verified proxies","هنوز پروکسی تأییدشده‌ای دریافت نشده است.":"No verified proxies received yet.",
    "وضعیت زنده پراکسی‌ها":"Live proxy status","برای مشاهده نتایج، اسکن را اجرا کنید.":"Run a scan to see results.",
    "تمام پورت‌های باز شناسایی‌شده":"All discovered open ports","هنوز نتیجه‌ای ثبت نشده است.":"No results recorded yet.",
    "زبان، پوسته، هم‌زمانی اتصال‌ها، Timeout و تنظیمات پیشرفته برنامه در این بخش قرار می‌گیرند.":"Language, theme, connection concurrency, timeouts, and advanced preferences.",
    "رابط کاربری پیشنهادی برای نسخه Rust":"Rust desktop interface",
    "آدرس":"Address","پروتکل":"Protocol","IP خروجی":"Exit IP","تأخیر":"Latency","آپ‌تایم":"Uptime",
    "قطع/وصل":"Flaps","بنر":"Banner","وضعیت عملیات":"Operation status",

    "◫ نمای کلی":"◫ Overview","⌕ اسکنر پورت":"⌕ Port Scanner","◎ مانیتور پروکسی":"◎ Proxy Monitor","▤ نتایج اسکن":"▤ Scan Results","⚙ تنظیمات":"⚙ Settings",
    "▶　شروع اسکن":"▶　Start scan","■　توقف":"■　Stop","پورت‌ها / محدوده":"Ports / range",
    "۶٫۷٪ از کل بررسی‌ها":"6.7% of all checks","در انتظار نتایج زنده…":"Waiting for live results…","در انتظار پروکسی‌های تأییدشده…":"Waiting for verified proxies…",
    "پیش‌نمایش مرورگر؛ برای اجرای اسکن واقعی برنامه دسکتاپ را اجرا کنید.":"Browser preview. Launch the desktop app to run real scans.",
    "این صفحه داخل WebView برنامه به موتور Rust متصل می‌شود.":"This WebView connects to the Rust scan engine.",
    "اسکن هوشمند + بررسی پروکسی":"Smart scan + proxy verification","فقط اسکن پورت":"Port scan only","فقط بررسی پروکسی":"Proxy verification only",
    "مانیتورینگ تکرارشونده":"Recurring monitor","هم‌زمانی پورت (۴ تا ۱۰۰۰)":"Port concurrency (4–1000)",
    "هم‌زمانی پروکسی (۴ تا ۴۰۰)":"Proxy concurrency (4–400)","فاصله مانیتورینگ (ثانیه)":"Monitoring interval (seconds)",
    "تعداد دورها (۰ = نامحدود)":"Rounds (0 = unlimited)","فعال":"Online","غیرفعال":"Offline",
    "۶٫۷٪ از کل بررسی‌ها":"6.7% of all checks","رابط کاربری پیشنهادی برای نسخه Rust":"Rust desktop interface",
    "پیش‌نمایش مرورگر؛ برای اسکن واقعی برنامه دسکتاپ را اجرا کنید.":"Browser preview only. Launch the desktop app for real scans."
,

    "NETWORK INTELLIGENCE / DESKTOP":"هوشمندی شبکه / دسکتاپ","PRO · NETWORK TOOLS":"ابزارهای شبکه حرفه‌ای",
    "QUICK ACTION":"اقدام سریع","RECENT ACTIVITY":"فعالیت اخیر","LIVE SNAPSHOT":"نمای زنده",
    "RUST SCAN ENGINE":"موتور اسکن Rust","LIVE RESULTS":"نتایج زنده","PROXY MONITOR":"پایش پروکسی",
    "LIVE PROXY MONITOR":"پایش زنده پروکسی","OPEN PORT DISCOVERY":"شناسایی پورت‌های باز",
    "VERIFIED PROXIES":"پروکسی‌های تأییدشده","NETWORK TOOLS":"ابزارهای شبکه"
,

    "۰ نتیجه":"0 results","۰ پروکسی":"0 proxies","هنوز پروکسی‌ای ثبت نشده است.":"No proxies recorded yet."

  };
  let language = "fa", portCount = 0, proxyCount = 0, scanRunning = false, listenerReady = false;
  const originalText = new Map();
  const englishToPersian = {
    "WORKSPACE": "فضای کاری",
    "PREFERENCES": "تنظیمات برگزیده",
    "v4.1 · UI Preview": "v4.1 · پیش‌نمایش رابط",
    "Timeout پورت (ms)": "مهلت پورت (میلی‌ثانیه)",
    "Timeout پروکسی (ms)": "مهلت پروکسی (میلی‌ثانیه)"
  };
  const invoke = window.__TAURI__?.core?.invoke;
  const listen = window.__TAURI__?.event?.listen;

  const tr = (fa, en) => language === "fa" ? fa : en;
  function translateStatic() {
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    let node;
    while ((node = walker.nextNode())) {
      if (!originalText.has(node)) originalText.set(node, node.nodeValue);
      const raw = originalText.get(node), key = raw.trim();
      if (language === "en") {
        node.nodeValue = translations[key] ? raw.replace(key, translations[key]) : raw;
      } else {
        const fa = englishToPersian[key] || Object.keys(translations).find(source => translations[source] === key && source !== key);
        node.nodeValue = fa ? raw.replace(key, fa) : raw;
      }
    }
    document.documentElement.lang = language;
    document.documentElement.dir = language === "fa" ? "rtl" : "ltr";
    document.body.classList.toggle("english", language === "en");
    $("language-toggle").textContent = language === "fa" ? "EN" : "FA";
    $("language-toggle").title = tr("تغییر زبان به انگلیسی", "Switch language to Persian");
    $("theme-toggle").title = tr("تغییر پوسته", "Toggle theme");
    $("target").placeholder = tr("برای مثال 192.168.1.1", "e.g. 192.168.1.1");
    $("scan-targets").placeholder = "192.168.1.1\n192.168.1.0/24\nexample.com";
    const modeLabels = {
      smart: tr("اسکن هوشمند + بررسی پروکسی", "Smart scan + proxy verification"),
      ports: tr("فقط اسکن پورت", "Port scan only"),
      proxy: tr("فقط بررسی پروکسی", "Proxy verification only"),
      recurring: tr("مانیتورینگ تکرارشونده", "Recurring monitor")
    };
    ["quick-mode", "scan-mode"].forEach(id => {
      Array.from($(id).options).forEach(option => {
        if (modeLabels[option.value]) option.textContent = modeLabels[option.value];
      });
    });
    $("page-title").textContent = views[currentView][language === "fa" ? 0 : 1];
  }
  let currentView = "overview";
  function showView(name) {
    currentView = name;
    document.querySelectorAll(".view").forEach(v => v.classList.toggle("active", v.id === name));
    document.querySelectorAll(".nav-item").forEach(b => b.classList.toggle("active", b.dataset.view === name));
    $("page-title").textContent = views[name][language === "fa" ? 0 : 1];
  }
  document.querySelectorAll("[data-view]").forEach(b => b.addEventListener("click", () => showView(b.dataset.view)));
  document.querySelectorAll("[data-go]").forEach(b => b.addEventListener("click", () => showView(b.dataset.go)));
  $("language-toggle").addEventListener("click", () => {
    language = language === "fa" ? "en" : "fa";
    translateStatic();
  });
  $("theme-toggle").addEventListener("click", () => document.body.classList.toggle("light"));

  function setRunning(running, message) {
    scanRunning = running;
    $("start-scan").disabled = running;
    $("stop-scan").disabled = !running;
    $("start-quick").disabled = running;
    $("engine-status").textContent = message || (running
      ? tr("اسکن در حال اجراست…", "Scan is running…")
      : tr("آماده دریافت دستور", "Ready"));
    $("scan-hint").textContent = message || (running
      ? tr("موتور Rust در حال پردازش اهداف است.", "The Rust engine is processing targets.")
      : tr("فرمان اسکن مستقیماً به موتور Rust ارسال می‌شود.", "Scan commands are sent directly to the Rust engine."));
    document.querySelectorAll(".live-pill").forEach(el => el.classList.toggle("scanning", running));
  }
  function requestFromForm(quick) {
    return {
      targets: quick ? $("target").value : $("scan-targets").value,
      ports: quick ? $("quick-ports").value : $("scan-ports").value,
      mode: quick ? $("quick-mode").value : $("scan-mode").value,
      portConcurrency: Number($("port-concurrency").value || 100),
      proxyConcurrency: Number($("proxy-concurrency").value || 50),
      portTimeoutMs: Number($("port-timeout").value || 1500),
      proxyTimeoutMs: Number($("proxy-timeout").value || 3500),
      recurringIntervalSec: Number($("recurring-interval").value || 10),
      recurringMaxRounds: Number($("recurring-rounds").value || 0),
      skipSsh: true
    };
  }
  function resetResults() {
    portCount = 0; proxyCount = 0;
    $("live-port-results").innerHTML = '<tr><td colspan="5" class="empty-row">' + tr("در انتظار نتایج زنده…", "Waiting for live results…") + '</td></tr>';
    $("live-proxy-results").innerHTML = '<tr><td colspan="7" class="empty-row">' + tr("در انتظار پروکسی‌های تأییدشده…", "Waiting for verified proxies…") + '</td></tr>';
    $("results-port-rows").innerHTML = "";
    $("proxy-page-results").innerHTML = "";
    $("results-proxy-rows").innerHTML = "";
    $("live-count").textContent = countText(0, "result");
    $("proxy-count").textContent = countText(0, "proxy");
    $("results-port-count").textContent = countText(0, "result");
    $("proxy-count-page").textContent = countText(0, "proxy");
    $("scan-progress").style.width = "0%";
    $("stat-checked").textContent = "0";
    $("stat-open").textContent = "0";
    $("stat-proxies").textContent = "0";
  }
  function countText(n, kind) {
    return language === "fa"
      ? n.toLocaleString("fa-IR") + (kind === "proxy" ? " پروکسی" : " نتیجه")
      : n.toLocaleString(language === "fa" ? "fa-IR" : "en-US") + (kind === "proxy" ? (n === 1 ? " proxy" : " proxies") : (n === 1 ? " result" : " results"));
  }
  async function startScan(quick) {
    if (!invoke) {
      const msg = tr("برای اجرای اسکن، برنامه دسکتاپ NETworkManager Pro را اجرا کنید.", "Run the NETworkManager Pro desktop app to start a real scan.");
      $("scan-hint").textContent = msg; $("engine-status").textContent = msg; return;
    }
    const req = requestFromForm(quick);
    if (!req.targets.trim()) {
      $("engine-status").textContent = tr("ابتدا هدف اسکن را وارد کنید.", "Enter a scan target first.");
      showView("scanner"); return;
    }
    if (quick) { $("scan-targets").value = req.targets; $("scan-ports").value = req.ports; }
    resetResults();
    setRunning(true, tr("در حال راه‌اندازی اسکن…", "Starting scan…"));
    showView("scanner");
    try {
      await invoke("start_scan", { request: req });
      $("engine-status").textContent = tr("اسکن با موفقیت آغاز شد.", "Scan started successfully.");
    } catch (error) {
      const message = localizeError(error);
      setRunning(false, message);
      $("scan-hint").textContent = message;
    }
  }
  $("start-quick").addEventListener("click", () => startScan(true));
  $("start-scan").addEventListener("click", () => startScan(false));
  $("stop-scan").addEventListener("click", async () => {
    if (!invoke || !scanRunning) return;
    $("stop-scan").disabled = true;
    $("engine-status").textContent = tr("درخواست توقف ارسال شد؛ منتظر پایان عملیات شبکه هستیم…", "Stop requested; waiting for active network operations…");
    try { await invoke("stop_scan"); }
    catch (error) {
      $("engine-status").textContent = localizeError(error);
      $("stop-scan").disabled = false;
    }
  });

  function upsertRow(tbody, key, row) {
    const existing = Array.from(tbody.querySelectorAll("tr[data-key]")).find(item => item.dataset.key === key);
    if (existing) existing.replaceWith(row); else tbody.prepend(row);
    return !existing;
  }
  function addPort(p) {
    const key = p.ip + ":" + p.port, tr = document.createElement("tr"); tr.dataset.key = key;
    [p.ip, p.port, p.service, (p.latencyMs ?? 0) + " ms", p.banner || "—"].forEach((value, i) => {
      const td = document.createElement("td"); td.textContent = value;
      if (i < 2 || i === 3) td.className = "mono";
      tr.appendChild(td);
    });
    const isNew = upsertRow($("live-port-results"), key, tr);
    upsertRow($("results-port-rows"), key, tr.cloneNode(true));
    if (isNew) portCount++;
    $("live-count").textContent = countText(portCount, "result");
    $("results-port-count").textContent = countText(portCount, "result");
    $("stat-open").textContent = portCount.toLocaleString(language === "fa" ? "fa-IR" : "en-US");
  }
  function addProxy(p) {
    const key = p.ip + ":" + p.port;
    const row = document.createElement("tr");
    row.dataset.key = key;
    const values = [key, p.protocol, p.exitIp || "—", (p.latencyMs ?? 0) + " ms", (p.uptimePct ?? 0) + "%", p.flaps ?? 0,
      p.online ? tr("فعال", "Online") : tr("غیرفعال", "Offline")];
    values.forEach((value, i) => {
      const td = document.createElement("td");
      td.textContent = value;
      if (i === 0 || i === 3) td.className = "mono";
      if (i === 6) {
        const badge = document.createElement("span");
        badge.className = "badge " + (p.online ? "success" : "danger");
        badge.textContent = value;
        td.textContent = "";
        td.appendChild(badge);
      }
      row.appendChild(td);
    });
    const isNew = upsertRow($("live-proxy-results"), key, row);
    upsertRow($("proxy-page-results"), key, row.cloneNode(true));
    upsertRow($("results-proxy-rows"), key, row.cloneNode(true));
    if (isNew) proxyCount++;
    $("proxy-count").textContent = countText(proxyCount, "proxy");
    $("proxy-count-page").textContent = countText(proxyCount, "proxy");
    $("stat-proxies").textContent = proxyCount.toLocaleString(language === "fa" ? "fa-IR" : "en-US");
  }
  function localizeEngineMessage(message) {
    if (language !== "fa") return message;
    let m = message.match(/^\[Round #(\d+)\] Scanning ([\d,]+) target ports\.\.\.$/);
    if (m) return "دور " + m[1] + ": در حال اسکن " + m[2] + " پورت هدف…";
    m = message.match(/^🔄 Round #(\d+) finished — Next Round #(\d+) in (\d+)s\.\.\. \(Proxies: (\d+) \| Flapping: (\d+)\)$/);
    if (m) return "دور " + m[1] + " پایان یافت؛ دور " + m[2] + " تا " + m[3] + " ثانیه دیگر آغاز می‌شود (پروکسی: " + m[4] + "، ناپایدار: " + m[5] + ")";
    m = message.match(/^✅ Finished! Open Ports: (\d+) \| Verified Proxies: (\d+) \| Flapping: (\d+) \(Saved in \/output\)$/);
    if (m) return "پایان اسکن؛ پورت باز: " + m[1] + "، پروکسی تأییدشده: " + m[2] + "، ناپایدار: " + m[3] + " (ذخیره در output)";
    return message;
  }
  function localizeError(error) {
    const message = String(error);
    const known = {
      "Enter at least one target IP, hostname, or range.": "حداقل یک IP، نام میزبان یا محدوده وارد کنید.",
      "A scan is already running. Stop it before starting another.": "یک اسکن در حال اجراست؛ ابتدا آن را متوقف کنید.",
      "A scan is already running.": "یک اسکن در حال اجراست.",
      "Scan state is unavailable.": "وضعیت اسکن در دسترس نیست."
    };
    return language === "fa" ? (known[message] || message) : message;
  }

  function onScanEvent(payload) {
    switch (payload.type) {
      case "status":
        $("engine-status").textContent = localizeEngineMessage(payload.message);
        break;
      case "progress":
        $("scan-progress").style.width = Math.max(0, Math.min(100, payload.percent)) + "%";
        break;
      case "openPort": addPort(payload); break;
      case "proxy": addProxy(payload); break;
      case "counters":
        $("stat-checked").textContent = Number(payload.checked).toLocaleString(language === "fa" ? "fa-IR" : "en-US");
        $("stat-open").textContent = Number(payload.open).toLocaleString(language === "fa" ? "fa-IR" : "en-US");
        $("stat-proxies").textContent = Number(payload.proxies).toLocaleString(language === "fa" ? "fa-IR" : "en-US");
        break;
      case "finished":
        setRunning(false, tr("اسکن به پایان رسید.", "Scan finished."));
        $("scan-progress").style.width = "100%";
        break;
    }
  }

  async function initialize() {
    translateStatic();
    if (!invoke) {
      $("engine-status").textContent = tr("رابط در حالت پیش‌نمایش مرورگر است؛ اسکن واقعی فقط در برنامه دسکتاپ اجرا می‌شود.", "Browser preview only. Real scans require the desktop application.");
      $("scan-hint").textContent = tr("API دسکتاپ در دسترس نیست. برنامه NETworkManager Pro را اجرا کنید.", "Desktop API unavailable. Launch NETworkManager Pro.");
      // Keep controls clickable so the user sees a clear diagnostic instead of inert buttons.
      return;
    }

    // Do not block scan start on event-listener registration. IPC commands are
    // authoritative; live events are a best-effort enhancement.
    $("start-scan").disabled = false;
    $("start-quick").disabled = false;
    $("stop-scan").disabled = true;
    if (listen) {
      try {
        await listen("scan-event", event => onScanEvent(event.payload));
        listenerReady = true;
      } catch (error) {
        listenerReady = false;
        $("scan-hint").textContent = tr("شنونده رویداد فعال نشد: ", "Live event listener unavailable: ") + String(error);
      }
    }

    try {
      const active = await invoke("scan_status");
      setRunning(Boolean(active), active ? tr("اسکن در حال اجراست…", "Scan is running…") : tr("آماده دریافت دستور", "Ready"));
      const methods = await invoke("get_methods");
      if (methods?.length) $("scan-hint").textContent = tr(
        methods.length + " پروفایل اسکن از موتور Rust بارگذاری شد.",
        methods.length + " scan profiles loaded from the Rust engine."
      );
    } catch (error) {
      // Keep Start enabled; start_scan will surface the actual IPC error.
      $("engine-status").textContent = tr("بررسی اولیه موتور ناموفق بود: ", "Initial engine check failed: ") + String(error);
    }
  }
  initialize();
})();
