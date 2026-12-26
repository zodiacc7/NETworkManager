(() => {
  const titleMap = {overview:"نمای کلی",scanner:"اسکنر پورت",proxies:"مانیتور پروکسی",results:"نتایج اسکن",settings:"تنظیمات"};
  function showView(name) {
    document.querySelectorAll(".view").forEach(v => v.classList.toggle("active", v.id === name));
    document.querySelectorAll(".nav-item").forEach(b => b.classList.toggle("active", b.dataset.view === name));
    document.getElementById("page-title").textContent = titleMap[name] || titleMap.overview;
  }
  document.querySelectorAll("[data-view]").forEach(b => b.addEventListener("click", () => showView(b.dataset.view)));
  document.querySelectorAll("[data-go]").forEach(b => b.addEventListener("click", () => showView(b.dataset.go)));
  document.getElementById("theme-toggle").addEventListener("click", () => document.body.classList.toggle("light"));
  document.getElementById("start-demo").addEventListener("click", () => {
    document.getElementById("scan-hint").textContent = "حالت پیش‌نمایش: اتصال به موتور Rust هنوز پیاده‌سازی نشده است.";
  });
})();