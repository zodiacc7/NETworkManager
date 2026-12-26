(() => {
  const titleMap = {overview:"نمای کلی",scanner:"اسکنر پورت",proxies:"مانیتور پروکسی",results:"نتایج اسکن",settings:"تنظیمات"};
  const $ = id => document.getElementById(id);
  let portCount = 0, proxyCount = 0, scanRunning = false;
  const invoke = window.__TAURI__?.core?.invoke;
  const listen = window.__TAURI__?.event?.listen;

  function showView(name) {
    document.querySelectorAll(".view").forEach(v => v.classList.toggle("active", v.id === name));
    document.querySelectorAll(".nav-item").forEach(b => b.classList.toggle("active", b.dataset.view === name));
    $("page-title").textContent = titleMap[name] || titleMap.overview;
  }
  document.querySelectorAll("[data-view]").forEach(b => b.addEventListener("click", () => showView(b.dataset.view)));
  document.querySelectorAll("[data-go]").forEach(b => b.addEventListener("click", () => showView(b.dataset.go)));
  $("theme-toggle").addEventListener("click", () => document.body.classList.toggle("light"));

  function setRunning(running, message) {
    scanRunning = running;
    $("start-scan").disabled = running;
    $("stop-scan").disabled = !running;
    $("start-quick").disabled = running;
    $("engine-status").textContent = message || (running ? "اسکن در حال اجراست…" : "آماده دریافت دستور");
    $("scan-hint").textContent = message || (running ? "موتور Rust در حال پردازش اهداف است." : "فرمان اسکن مستقیماً به موتور Rust ارسال می‌شود.");
    $("live-pill")?.classList.toggle("scanning", running);
  }
  function requestFromForm(quick) {
    const targets = quick ? $("target").value : $("scan-targets").value;
    const ports = quick ? $("quick-ports").value : $("scan-ports").value;
    return {
      targets, ports,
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
  async function startScan(quick) {
    if (!invoke) {
      const msg = "رابط خارج از برنامه دسکتاپ باز شده است. برای اجرای اسکن، NETworkManager Pro را اجرا کنید.";
      $("scan-hint").textContent = msg; $("engine-status").textContent = msg; return;
    }
    const req = requestFromForm(quick);
    if (!req.targets.trim()) { $("engine-status").textContent = "ابتدا هدف اسکن را وارد کنید."; showView("scanner"); return; }
    if (quick) $("scan-targets").value = req.targets;
    if (quick) $("scan-ports").value = req.ports;
    try {
      const message = await invoke("start_scan", {request:req});
      portCount = 0; proxyCount = 0;
      $("live-port-results").innerHTML = '<tr><td colspan="5" class="empty-row">در انتظار نتایج زنده…</td></tr>';
      $("live-proxy-results").innerHTML = '<tr><td colspan="6" class="empty-row">در انتظار پروکسی‌های تأییدشده…</td></tr>';
      $("live-count").textContent = "۰ نتیجه"; $("proxy-count").textContent = "۰ پروکسی"; $("results-port-count").textContent = "۰ نتیجه"; $("proxy-count-page").textContent = "۰ پروکسی";
      setRunning(true, message);
      showView("scanner");
    } catch (error) {
      $("engine-status").textContent = String(error);
      $("scan-hint").textContent = String(error);
    }
  }
  $("start-quick").addEventListener("click", () => startScan(true));
  $("start-scan").addEventListener("click", () => startScan(false));
  $("stop-scan").addEventListener("click", async () => {
    if (!invoke) return;
    try { $("engine-status").textContent = await invoke("stop_scan"); }
    catch (error) { $("engine-status").textContent = String(error); }
  });

  function upsertRow(tbody, key, row) {
    const existing = Array.from(tbody.querySelectorAll("tr[data-key]")).find(item => item.dataset.key === key);
    if (existing) existing.replaceWith(row);
    else tbody.prepend(row);
    return !existing;
  }
  function addPort(p) {
    const key = p.ip + ":" + p.port;
    const tr = document.createElement("tr"); tr.dataset.key = key;
    [p.ip, p.port, p.service, (p.latencyMs ?? 0) + " ms", p.banner || "—"].forEach((value, i) => {
      const td = document.createElement("td"); td.textContent = value;
      if (i < 2 || i === 3) td.className = "mono";
      tr.appendChild(td);
    });
    const isNew = upsertRow($("live-port-results"), key, tr);
    upsertRow($("results-port-rows"), key, tr.cloneNode(true));
    if (isNew) portCount++;
    $("live-count").textContent = portCount.toLocaleString("fa-IR") + " نتیجه";
    $("results-port-count").textContent = portCount.toLocaleString("fa-IR") + " نتیجه";
    $("stat-open").textContent = portCount.toLocaleString("en-US");
  }
  function addProxy(p) {
    const key = p.ip + ":" + p.port;
    const tr = document.createElement("tr"); tr.dataset.key = key;
    const values = [p.ip + ":" + p.port, p.protocol, p.exitIp || "—", (p.latencyMs ?? 0) + " ms", (p.uptimePct ?? 0) + "%", p.flaps ?? 0, p.online ? "فعال" : "غیرفعال"];
    values.forEach((value, i) => {
      const td = document.createElement("td"); td.textContent = value;
      if (i === 0 || i === 3) td.className = "mono";
      if (i === 6) { const badge = document.createElement("span"); badge.className = "badge " + (p.online ? "success" : "danger"); badge.textContent = value; td.textContent = ""; td.appendChild(badge); }
      tr.appendChild(td);
    });
    const isNew = upsertRow($("live-proxy-results"), key, tr);
    upsertRow($("proxy-page-results"), key, tr.cloneNode(true));
    upsertRow($("results-proxy-rows"), key, tr.cloneNode(true));
    if (isNew) proxyCount++;
    $("proxy-count").textContent = proxyCount.toLocaleString("fa-IR") + " پروکسی";
    $("proxy-count-page").textContent = proxyCount.toLocaleString("fa-IR") + " پروکسی";
    $("stat-proxies").textContent = proxyCount.toLocaleString("en-US");
  }
  function onScanEvent(payload) {
    switch (payload.type) {
      case "status": $("engine-status").textContent = payload.message; break;
      case "progress": $("scan-progress").style.width = Math.max(0, Math.min(100, payload.percent)) + "%"; break;
      case "openPort": addPort(payload); break;
      case "proxy": addProxy(payload); break;
      case "counters":
        $("stat-checked").textContent = Number(payload.checked).toLocaleString("en-US");
        $("stat-open").textContent = Number(payload.open).toLocaleString("en-US");
        $("stat-proxies").textContent = Number(payload.proxies).toLocaleString("en-US");
        break;
      case "finished": setRunning(false, "اسکن به پایان رسید."); $("scan-progress").style.width = "100%"; break;
    }
  }
  if (listen) listen("scan-event", event => onScanEvent(event.payload)).catch(err => {
    $("engine-status").textContent = "دریافت رویدادهای موتور ناموفق بود: " + err;
  });
  if (invoke) {
    invoke("get_methods").then(methods => {
      const hint = $("scan-hint");
      if (hint && methods.length) hint.textContent = methods.length + " پروفایل اسکن از موتور Rust بارگذاری شد.";
    }).catch(() => {});
  }
  if (!invoke) {
    $("engine-status").textContent = "پیش‌نمایش مرورگر؛ برای اسکن واقعی برنامه دسکتاپ را اجرا کنید.";
    $("scan-hint").textContent = "این صفحه داخل WebView برنامه به موتور Rust متصل می‌شود.";
  }
})();