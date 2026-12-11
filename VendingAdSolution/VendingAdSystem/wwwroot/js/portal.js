// VendAD portal shell: toasts, menus, modals, mobile navigation.
(function () {
  "use strict";

  var FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

  window.getRequestVerificationToken = function () {
    var meta = document.querySelector('meta[name="request-verification-token"]');
    return meta ? meta.content : "";
  };

  // ---------- Toasts ----------
  var TOAST = {
    success: { title: "Done", icon: "bi-check-circle-fill" },
    error: { title: "Something went wrong", icon: "bi-exclamation-octagon-fill" },
    warning: { title: "Heads up", icon: "bi-exclamation-triangle-fill" }
  };

  window.showToast = function (message, type, title) {
    if (!message) return;
    var stack = document.getElementById("toastStack");
    if (!stack) return;
    var kind = TOAST[type] ? type : "success";
    var toast = document.createElement("div");
    toast.className = "toast toast--" + kind;
    toast.setAttribute("role", kind === "error" ? "alert" : "status");
    toast.innerHTML =
      '<i class="bi ' + TOAST[kind].icon + ' toast__icon" aria-hidden="true"></i>' +
      '<div><div class="toast__title"></div><div class="toast__msg"></div></div>' +
      '<button type="button" class="toast__close" aria-label="Dismiss notification"><i class="bi bi-x-lg" aria-hidden="true"></i></button>';
    toast.querySelector(".toast__title").textContent = title || TOAST[kind].title;
    toast.querySelector(".toast__msg").textContent = message;
    var timer;
    function dismiss() {
      clearTimeout(timer);
      toast.classList.remove("is-shown");
      setTimeout(function () { toast.remove(); }, 200);
    }
    toast.querySelector(".toast__close").addEventListener("click", dismiss);
    toast.addEventListener("mouseenter", function () { clearTimeout(timer); });
    toast.addEventListener("mouseleave", function () { timer = setTimeout(dismiss, 3000); });
    stack.appendChild(toast);
    requestAnimationFrame(function () { toast.classList.add("is-shown"); });
    timer = setTimeout(dismiss, kind === "error" ? 7000 : 4500);
  };

  // ---------- Menus ----------
  function closeMenus(except) {
    document.querySelectorAll("[data-menu-toggle][aria-expanded='true']").forEach(function (btn) {
      if (btn === except) return;
      btn.setAttribute("aria-expanded", "false");
      var menu = document.getElementById(btn.getAttribute("aria-controls"));
      if (menu) menu.classList.remove("is-open");
    });
  }

  document.addEventListener("click", function (event) {
    var toggle = event.target.closest("[data-menu-toggle]");
    if (toggle) {
      var menu = document.getElementById(toggle.getAttribute("aria-controls"));
      var open = toggle.getAttribute("aria-expanded") !== "true";
      closeMenus(toggle);
      toggle.setAttribute("aria-expanded", open ? "true" : "false");
      if (menu) {
        menu.classList.toggle("is-open", open);
        if (open) {
          var first = menu.querySelector(FOCUSABLE);
          if (first && event.detail === 0) first.focus();
          menu.dispatchEvent(new CustomEvent("menu:open", { bubbles: true }));
        }
      }
      return;
    }
    // Picking an item runs its action, so the menu has done its job either way.
    if (!event.target.closest(".menu") || event.target.closest(".menu__item")) closeMenus();
  });

  // A menu item is hidden once its menu closes; hand focus back to the menu's button instead.
  function focusTarget(el) {
    var menu = el && el.closest(".menu");
    var toggle = menu && menu.id && document.querySelector("[aria-controls='" + menu.id + "']");
    return toggle || el;
  }

  // ---------- Modals ----------
  var openStack = [];

  function openModal(id, opener) {
    var modal = typeof id === "string" ? document.getElementById(id) : id;
    if (!modal) return;
    if (modal.parentElement !== document.body) document.body.appendChild(modal);
    modal.hidden = false;
    modal._opener = focusTarget(opener || document.activeElement);
    openStack.push(modal);
    document.body.classList.add("has-modal");
    var target = modal.querySelector("[autofocus]") || modal.querySelector(".modal__body " + FOCUSABLE) || modal.querySelector(FOCUSABLE);
    if (target) setTimeout(function () { target.focus(); }, 30);
    modal.dispatchEvent(new CustomEvent("modal:open"));
  }

  function closeModal(id) {
    var modal = typeof id === "string" ? document.getElementById(id) : id;
    if (!modal || modal.hidden) return;
    modal.hidden = true;
    openStack = openStack.filter(function (m) { return m !== modal; });
    if (!openStack.length) document.body.classList.remove("has-modal");
    if (modal._opener && document.contains(modal._opener)) modal._opener.focus();
    modal.dispatchEvent(new CustomEvent("modal:close"));
  }

  document.addEventListener("click", function (event) {
    var opener = event.target.closest("[data-modal-open]");
    if (opener) {
      event.preventDefault();
      openModal(opener.getAttribute("data-modal-open"), opener);
      return;
    }
    var closer = event.target.closest("[data-modal-close]");
    if (closer) {
      var modal = closer.closest(".modal");
      if (modal) closeModal(modal);
    }
  });

  document.addEventListener("keydown", function (event) {
    var top = openStack[openStack.length - 1];
    if (event.key === "Escape") {
      if (top) { closeModal(top); return; }
      closeMenus();
      closeNav();
      return;
    }
    if (event.key === "Tab" && top) {
      var items = Array.prototype.filter.call(top.querySelectorAll(FOCUSABLE), function (el) { return el.offsetParent !== null; });
      if (!items.length) return;
      var first = items[0], last = items[items.length - 1];
      if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
      else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
    }
  });

  // ---------- Confirm dialog ----------
  // <button data-confirm="Delete this device?" data-confirm-detail="..." data-confirm-action="Delete device">
  var confirmModal;
  function ensureConfirm() {
    if (confirmModal) return confirmModal;
    confirmModal = document.createElement("div");
    confirmModal.className = "modal";
    confirmModal.id = "confirmModal";
    confirmModal.hidden = true;
    confirmModal.setAttribute("role", "alertdialog");
    confirmModal.setAttribute("aria-modal", "true");
    confirmModal.setAttribute("aria-labelledby", "confirmTitle");
    confirmModal.setAttribute("aria-describedby", "confirmDetail");
    confirmModal.innerHTML =
      '<div class="modal__scrim" data-modal-close></div>' +
      '<div class="modal__panel modal__panel--sm">' +
      '<div class="modal__head"><span class="modal__icon modal__icon--bad"><i class="bi bi-exclamation-triangle" aria-hidden="true"></i></span>' +
      '<div><h2 class="modal__title" id="confirmTitle"></h2><p class="modal__sub" id="confirmDetail"></p></div></div>' +
      '<div class="modal__foot"><button type="button" class="btn btn--secondary" data-modal-close autofocus>Cancel</button>' +
      '<button type="button" class="btn btn--danger-solid" data-confirm-ok></button></div></div>';
    document.body.appendChild(confirmModal);
    return confirmModal;
  }

  function confirmAction(trigger, onConfirm) {
    var modal = ensureConfirm();
    modal.querySelector("#confirmTitle").textContent = trigger.getAttribute("data-confirm");
    modal.querySelector("#confirmDetail").textContent = trigger.getAttribute("data-confirm-detail") || "This can't be undone.";
    var ok = modal.querySelector("[data-confirm-ok]");
    ok.textContent = trigger.getAttribute("data-confirm-action") || "Delete";
    ok.onclick = function () { closeModal(modal); onConfirm(); };
    openModal(modal, trigger);
  }

  document.addEventListener("click", function (event) {
    var trigger = event.target.closest("[data-confirm]");
    if (!trigger || trigger._confirmed) return;
    event.preventDefault();
    confirmAction(trigger, function () {
      trigger._confirmed = true;
      if (trigger.form && trigger.type === "submit") {
        if (trigger.form.requestSubmit) trigger.form.requestSubmit(trigger);
        else trigger.form.submit();
      } else {
        trigger.click();
      }
      trigger._confirmed = false;
    });
  }, true);

  window.VendAD = { openModal: openModal, closeModal: closeModal, closeMenus: closeMenus, confirm: confirmAction };

  // ---------- Mobile navigation ----------
  function closeNav() {
    var toggle = document.querySelector("[data-nav-toggle]");
    if (!toggle || toggle.getAttribute("aria-expanded") !== "true") return;
    toggle.setAttribute("aria-expanded", "false");
    document.body.classList.remove("nav-open");
  }
  document.addEventListener("click", function (event) {
    var toggle = event.target.closest("[data-nav-toggle]");
    if (toggle) {
      var open = toggle.getAttribute("aria-expanded") !== "true";
      toggle.setAttribute("aria-expanded", open ? "true" : "false");
      document.body.classList.toggle("nav-open", open);
      return;
    }
    if (event.target.closest("[data-nav-close]")) closeNav();
  });

  // ---------- Server messages ----------
  document.addEventListener("DOMContentLoaded", function () {
    var data = document.getElementById("serverToasts");
    if (!data) return;
    try {
      JSON.parse(data.textContent).forEach(function (t) { window.showToast(t.message, t.type); });
    } catch (e) { /* malformed payload: nothing to show */ }
  });
})();
