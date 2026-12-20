// QuickSave
// 1) Loading state for simple forms marked with data-loading.
// 2) Live progress for the download form marked with data-progress.

document.querySelectorAll("form[data-loading]").forEach(function (form) {
  var btn = form.querySelector("button[type=submit]");
  if (!btn) return;
  var originalText = btn.textContent;

  function reset() {
    btn.disabled = false;
    btn.classList.remove("is-loading");
    btn.removeAttribute("aria-busy");
    btn.textContent = originalText;
  }

  form.addEventListener("submit", function () {
    btn.disabled = true;
    btn.classList.add("is-loading");
    btn.setAttribute("aria-busy", "true");
    btn.textContent = form.dataset.loading;
  });

  // Back button restores the page from cache with the button still disabled.
  window.addEventListener("pageshow", function (e) {
    if (e.persisted) reset();
  });
});

(function initProgress() {
  var form = document.querySelector("form[data-progress]");
  if (!form || !window.fetch) return; // falls back to the normal form post

  var btn = form.querySelector("button[type=submit]");
  var originalText = btn.textContent;
  var token = form.querySelector("input[name=__RequestVerificationToken]").value;

  var panel = document.getElementById("progress");
  var stageEl = document.getElementById("progress-stage");
  var pctEl = document.getElementById("progress-pct");
  var detailEl = document.getElementById("progress-detail");
  var fillEl = document.getElementById("progress-fill");
  var barEl = panel.querySelector("[role=progressbar]");
  var cancelBtn = document.getElementById("progress-cancel");
  var errorEl = document.getElementById("download-error");

  var jobId = null;
  var timer = null;
  var finished = false;
  var failures = 0;

  function setProgress(percent, stage, detail) {
    var p = Math.max(0, Math.min(100, percent));
    fillEl.style.width = p + "%";
    pctEl.textContent = Math.round(p) + "%";
    barEl.setAttribute("aria-valuenow", String(Math.round(p)));
    stageEl.textContent = stage;
    detailEl.textContent = detail || "";
  }

  function resetButton() {
    btn.disabled = false;
    btn.classList.remove("is-loading");
    btn.removeAttribute("aria-busy");
    btn.textContent = originalText;
  }

  function showError(message) {
    finished = true;
    clearTimeout(timer);
    panel.hidden = true;
    errorEl.textContent = message;
    errorEl.hidden = false;
    resetButton();
  }

  function detailText(d) {
    var parts = [];
    if (d.speed) parts.push(d.speed);
    if (d.eta) parts.push(d.eta + " left");
    return parts.join(" · ");
  }

  function handle(d) {
    if (d.status === "queued") {
      setProgress(0, "Waiting for a free slot…", "");
    } else if (d.status === "running") {
      setProgress(d.percent, d.stage, detailText(d));
    } else if (d.status === "done") {
      finished = true;
      setProgress(100, "Done", "Your download is starting.");
      cancelBtn.hidden = true;
      btn.textContent = "Downloaded";
      btn.classList.remove("is-loading");
      window.location.href = form.dataset.file + "?id=" + encodeURIComponent(jobId);
      setTimeout(function () {
        detailEl.innerHTML = 'Nothing happened? <a href="/">Start again</a>';
      }, 4000);
    } else if (d.status === "failed" || d.status === "cancelled") {
      showError(d.error || "The download didn't complete.");
    }
  }

  async function poll() {
    try {
      var res = await fetch(
        form.dataset.status + "?id=" + encodeURIComponent(jobId),
        { cache: "no-store" });

      if (res.status === 404) return showError("This download expired. Please try again.");
      if (!res.ok) throw new Error("bad status");

      failures = 0;
      handle(await res.json());
    } catch (e) {
      failures++;
      if (failures >= 5) return showError("Lost connection to the server. Please try again.");
    }
    if (!finished) timer = setTimeout(poll, 700);
  }

  form.addEventListener("submit", async function (e) {
    e.preventDefault();

    finished = false;
    failures = 0;
    errorEl.hidden = true;
    cancelBtn.hidden = false;
    btn.disabled = true;
    btn.classList.add("is-loading");
    btn.setAttribute("aria-busy", "true");
    btn.textContent = "Starting…";
    panel.hidden = false;
    setProgress(0, "Starting…", "");

    try {
      var res = await fetch(form.dataset.progress, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams(new FormData(form))
      });

      if (res.status === 429) {
        return showError("Too many requests. Wait a minute and try again.");
      }

      var data = await res.json().catch(function () { return {}; });
      if (!res.ok) return showError(data.error || "Couldn't start the download.");

      jobId = data.id;
      poll();
    } catch (err) {
      showError("Couldn't reach the server. Please try again.");
    }
  });

  cancelBtn.addEventListener("click", function () {
    if (!jobId) return;
    cancelBtn.disabled = true;
    fetch(form.dataset.cancel, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ id: jobId, __RequestVerificationToken: token })
    }).finally(function () { cancelBtn.disabled = false; });
    // the next poll reports "cancelled" and resets the page
  });

  window.addEventListener("pageshow", function (e) {
    if (e.persisted) { panel.hidden = true; resetButton(); }
  });
})();