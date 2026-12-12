// "Push content" side panel: devices, content, when. Posts to /portal/schedules/create.
// Open it with PushPanel.open({ deviceIds: [1, 2], mode: "now" | "schedule" }) or a [data-create-mode] button.
(function () {
  "use strict";

  var panel = document.getElementById("pushPanel");
  if (!panel) return;
  var form = document.getElementById("scheduleCreateForm");
  var data = JSON.parse(document.getElementById("pushData").textContent);
  var byId = {};
  data.devices.forEach(function (d) { byId[d.id] = d; });

  var q = function (sel) { return form.querySelector(sel); };
  var all = function (sel) { return Array.prototype.slice.call(form.querySelectorAll(sel)); };
  var deviceBoxes = all('input[name="DeviceIds"]');
  var mediaBoxes = all('input[name="MediaIds"]');
  var playlistRadios = all('input[name="playlistChoice"]');
  var fields = { name: q("#scheduleName"), sd: q("#startDate"), ed: q("#endDate"), st: q("#startTime"), et: q("#endTime") };
  var submit = q("#scheduleSubmitBtn");
  var kind = "media";

  function pad(n) { return String(n).padStart(2, "0"); }
  function day(d) { return d.getFullYear() + "-" + pad(d.getMonth() + 1) + "-" + pad(d.getDate()); }
  function addDays(d, n) { var x = new Date(d.getTime()); x.setDate(x.getDate() + n); return x; }
  function esc(s) { return String(s == null ? "" : s).replace(/[&<>"]/g, function (c) { return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]; }); }
  function plural(n, one, many) { return n + " " + (n === 1 ? one : many); }
  function shortDate(value) {
    if (!value) return "";
    var parts = value.split("-");
    return new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2])).toLocaleDateString("en-US", { month: "short", day: "numeric" });
  }

  function mode() { return q('input[name="when"]:checked').value; }
  function setMode(value) {
    q('input[name="when"][value="' + (value === "schedule" ? "schedule" : "now") + '"]').checked = true;
    update();
  }
  function chosenIds() { return deviceBoxes.filter(function (b) { return b.checked; }).map(function (b) { return Number(b.value); }); }
  function setDevices(ids) {
    var set = new Set(ids.map(Number));
    deviceBoxes.forEach(function (b) { b.checked = set.has(Number(b.value)); });
  }

  function setKind(value) {
    kind = value === "playlist" ? "playlist" : "media";
    q("#scheduleSourceTab").value = kind;
    q("#mediaSourcePanel").hidden = kind !== "media";
    q("#playlistSourcePanel").hidden = kind !== "playlist";
    all("[data-push-kind]").forEach(function (b) { b.setAttribute("aria-pressed", String(b.dataset.pushKind === kind)); });
    if (kind === "media") playlistRadios.forEach(function (r) { r.checked = false; });
    else mediaBoxes.forEach(function (b) { b.checked = false; });
    update();
  }

  // The content picked, as a short label for the summary and the default name.
  function content() {
    if (kind === "playlist") {
      var radio = playlistRadios.filter(function (r) { return r.checked; })[0];
      return radio ? { label: radio.dataset.name, empty: radio.dataset.count === "0" } : null;
    }
    var picked = mediaBoxes.filter(function (b) { return b.checked; });
    if (!picked.length) return null;
    return { label: picked.length === 1 ? picked[0].dataset.name : picked.length + " videos" };
  }

  function nowWindow() {
    var now = new Date();
    return { sd: day(now), ed: day(now), st: pad(now.getHours()) + ":" + pad(Math.min(now.getMinutes(), 58)), et: "23:59" };
  }
  function chosenWindow() {
    return mode() === "now" ? nowWindow() : { sd: fields.sd.value, ed: fields.ed.value, st: fields.st.value, et: fields.et.value };
  }
  function windowProblem() {
    if (mode() === "now") return "";
    var w = chosenWindow();
    if (!w.sd || !w.ed) return "Set both dates.";
    if (w.ed < w.sd) return "The end date can't be before the start date.";
    if (!w.st || !w.et) return "Set the daily start and end time.";
    if (w.et <= w.st) return "The daily window has to end after it starts, on the same day.";
    return "";
  }

  // Same rule as the server: an active schedule on the device whose dates and daily window overlap.
  function conflicts() {
    if (windowProblem()) return [];
    var w = chosenWindow();
    return chosenIds().map(function (id) { return byId[id]; }).filter(Boolean).map(function (d) {
      return { device: d, hits: d.busy.filter(function (b) { return b.sd <= w.ed && b.ed >= w.sd && b.st < w.et && w.st < b.et; }) };
    }).filter(function (c) { return c.hits.length; });
  }

  function renderDevices() {
    var ids = chosenIds();
    q("[data-push-count]").textContent = "(" + ids.length + ")";
    var chips = q("[data-push-chips]");
    if (chips) {
      chips.innerHTML = ids.length
        ? ids.map(function (id) {
            var d = byId[id];
            return '<span class="chip' + (d.online ? "" : " is-off") + '"><span class="code">' + esc(d.code) + '</span>' +
              '<button type="button" data-push-remove="' + id + '" aria-label="Remove ' + esc(d.code) + '"><i class="bi bi-x" aria-hidden="true"></i></button></span>';
          }).join("")
        : '<span class="none">No devices yet. Add them with the buttons below.</span>';
    }
    var off = ids.map(function (id) { return byId[id]; }).filter(function (d) { return d && !d.online; });
    var offBox = q("[data-push-offline]");
    if (offBox) {
      offBox.innerHTML = off.length
        ? '<p class="note note--warn">' + plural(off.length, "selected device is", "selected devices are") + " offline (" +
          esc(off.map(function (d) { return d.code; }).join(", ")) + "). " + (off.length === 1 ? "It updates" : "They update") + " when back online.</p>"
        : "";
    }
    var busy = conflicts();
    var busyBox = q("[data-push-conflicts]");
    if (busyBox) {
      busyBox.innerHTML = busy.length
        ? '<div class="note note--bad"><b>' + plural(busy.length, "device already has", "devices already have") + " a schedule in this window.</b> " +
          "Pause that schedule or remove the device." +
          '<ul class="note__list">' + busy.map(function (c) {
            var b = c.hits[0];
            return "<li><span class=\"code\">" + esc(c.device.code) + "</span> " + esc(b.name) + ", " + esc(b.st) + "–" + esc(b.et) + (c.hits.length > 1 ? " and " + (c.hits.length - 1) + " more" : "") + "</li>";
          }).join("") + "</ul>" +
          '<button type="button" class="btn btn--sm" data-push-drop-busy>Remove ' + plural(busy.length, "busy device", "busy devices") + "</button></div>"
        : "";
    }
    return busy.length;
  }

  function update() {
    var now = mode() === "now";
    q("[data-push-fields]").classList.toggle("is-dim", now);
    q("#scheduleActionType").value = now ? "immediate" : "schedule";
    submit.querySelector("i").className = now ? "bi bi-play-fill" : "bi bi-calendar-check";
    submit.querySelector("span").textContent = now ? "Play now" : "Create schedule";

    var busy = renderDevices();
    var ids = chosenIds();
    var picked = content();
    var problem = windowProblem();
    var error = q('[data-error-for="window"]');
    error.textContent = problem;
    error.hidden = !problem || !(fields.sd.value || fields.ed.value);

    var summary = q("#editorSummary");
    if (!ids.length) summary.textContent = "Pick at least one device.";
    else if (!picked) summary.textContent = "Pick a video or a playlist.";
    else if (picked.empty) summary.textContent = "That playlist has no videos yet.";
    else if (problem) summary.textContent = problem;
    else if (busy) summary.textContent = "Remove the busy devices or change the time window.";
    else {
      var w = chosenWindow();
      summary.innerHTML = now
        ? "Play <b>" + esc(picked.label) + "</b> on <b>" + plural(ids.length, "device", "devices") + "</b> now."
        : "Schedule <b>" + esc(picked.label) + "</b> on <b>" + plural(ids.length, "device", "devices") + "</b>, " +
          esc(w.st) + "–" + esc(w.et) + " daily, " + esc(shortDate(w.sd)) + (w.ed !== w.sd ? " to " + esc(shortDate(w.ed)) : "") + ".";
    }
    submit.disabled = !ids.length || !picked || !!picked.empty || !!problem || busy > 0;
    fields.name.placeholder = picked ? (now ? "Play now: " : "") + picked.label : "Named after the content if left empty";
  }

  function defaults() {
    var today = new Date();
    if (!fields.sd.value) fields.sd.value = day(today);
    if (!fields.ed.value) fields.ed.value = day(addDays(today, 6));
    if (!fields.st.value) fields.st.value = "06:00";
    if (!fields.et.value) fields.et.value = "22:00";
  }

  function open(options) {
    options = options || {};
    setDevices(options.deviceIds || []);
    mediaBoxes.forEach(function (b) { b.checked = false; });
    playlistRadios.forEach(function (r) { r.checked = false; });
    fields.name.value = "";
    defaults();
    var list = q("[data-push-list]");
    if (list) list.open = chosenIds().length === 0;
    setMode(options.mode === "schedule" ? "schedule" : "now");
    setKind(kind);
    panel.querySelector("#pushTitle").textContent = options.title || "Push content";
    VendAD.openModal(panel, options.opener);
  }

  form.addEventListener("click", function (e) {
    var add = e.target.closest("[data-push-add]");
    if (add) {
      setDevices(chosenIds().concat(add.dataset.pushAdd.split(",").filter(Boolean).map(Number)));
      update();
      return;
    }
    var remove = e.target.closest("[data-push-remove]");
    if (remove) {
      setDevices(chosenIds().filter(function (id) { return id !== Number(remove.dataset.pushRemove); }));
      update();
      return;
    }
    if (e.target.closest("[data-push-clear]")) { setDevices([]); update(); return; }
    if (e.target.closest("[data-push-drop-busy]")) {
      var busy = conflicts().map(function (c) { return c.device.id; });
      setDevices(chosenIds().filter(function (id) { return busy.indexOf(id) < 0; }));
      update();
      return;
    }
    var kindBtn = e.target.closest("[data-push-kind]");
    if (kindBtn) { setKind(kindBtn.dataset.pushKind); return; }
    if (e.target.closest("[data-push-when-schedule]") && mode() !== "schedule") setMode("schedule");
  });
  form.addEventListener("focusin", function (e) {
    if (e.target.closest("[data-push-fields]") && mode() !== "schedule") setMode("schedule");
  });
  form.addEventListener("change", update);
  form.addEventListener("input", function (e) { if (e.target.closest("[data-push-fields]")) update(); });

  form.addEventListener("submit", function (e) {
    update();
    if (submit.disabled) { e.preventDefault(); return; }
    var picked = content();
    if (mode() === "now") {
      var w = nowWindow();
      fields.sd.value = w.sd; fields.ed.value = w.ed; fields.st.value = w.st; fields.et.value = w.et;
    }
    if (!fields.name.value.trim()) fields.name.value = (mode() === "now" ? "Play now: " : "") + picked.label;
    var playlist = playlistRadios.filter(function (r) { return r.checked; })[0];
    q("#pushPlaylistId").value = kind === "playlist" && playlist ? playlist.value : "";
    q("#selectedSourcePlaylistId").value = q("#pushPlaylistId").value;
    submit.disabled = true;
    submit.querySelector("span").textContent = mode() === "now" ? "Starting…" : "Creating…";
  });

  document.addEventListener("click", function (e) {
    var trigger = e.target.closest("[data-create-mode]");
    if (!trigger) return;
    e.preventDefault();
    var schedule = trigger.dataset.createMode === "schedule";
    open({ mode: schedule ? "schedule" : "now", title: schedule ? "New schedule" : "Play now", opener: trigger });
  });

  window.PushPanel = { open: open };

  // A rejected request comes back as a draft: reopen the panel with it so nothing has to be picked again.
  if (data.draft) {
    var draft = JSON.parse(data.draft);
    setDevices(draft.deviceIds || []);
    fields.name.value = draft.Name || "";
    fields.sd.value = draft.startDate || "";
    fields.ed.value = draft.endDate || "";
    fields.st.value = draft.startTime || "";
    fields.et.value = draft.endTime || "";
    defaults();
    var playlistId = draft.PlaylistId || draft.selectedSourcePlaylistId;
    setKind(playlistId ? "playlist" : "media");
    if (playlistId) playlistRadios.forEach(function (r) { r.checked = Number(r.value) === Number(playlistId); });
    var mediaIds = (draft.mediaIds || []).map(String);
    if (!playlistId) mediaBoxes.forEach(function (b) { b.checked = mediaIds.indexOf(b.value) >= 0; });
    q('input[name="when"][value="' + (draft.actionType === "immediate" ? "now" : "schedule") + '"]').checked = true;
    update();
    VendAD.openModal(panel);
  } else {
    defaults();
    update();
  }
})();
