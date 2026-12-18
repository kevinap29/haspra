import { buildApprovalNotificationBody } from './utils.js';

export function createNotificationController(ctx) {
  const { ui, dom, toast } = ctx;

  function getAdminHost() {
    return (typeof window !== 'undefined' && window.location && window.location.host) || '127.0.0.1:5101';
  }

  function readInitialNotifyEnabled() {
    const granted = typeof Notification !== 'undefined' && Notification.permission === 'granted';
    let saved = null;
    try { saved = localStorage.getItem('haspra_notify_enabled'); } catch (_) { /* ignore */ }
    if (saved === 'true') return granted;
    if (saved === 'false') return false;
    return granted;
  }

  function renderNotifyButton() {
    if (!dom.btnNotify) return;
    if (typeof Notification === 'undefined') {
      dom.btnNotify.textContent = 'Alerts: N/A';
      dom.btnNotify.className = 'btn';
      dom.btnNotify.disabled = true;
      dom.btnNotify.setAttribute('aria-pressed', 'false');
      dom.btnNotify.title = 'Desktop notifications are not supported by this browser';
      return;
    }
    const perm = Notification.permission;
    if (perm === 'denied') {
      dom.btnNotify.textContent = 'Alerts: Blocked';
      dom.btnNotify.className = 'btn';
      dom.btnNotify.disabled = false;
      dom.btnNotify.setAttribute('aria-pressed', 'false');
      dom.btnNotify.title = 'Notifications are blocked \u2014 allow notifications for ' + getAdminHost() + ' in browser site settings';
      return;
    }
    if (perm === 'granted' && ui.notificationsEnabled) {
      dom.btnNotify.textContent = 'Alerts: ON';
      dom.btnNotify.className = 'btn btn-teal';
      dom.btnNotify.disabled = false;
      dom.btnNotify.setAttribute('aria-pressed', 'true');
      dom.btnNotify.title = 'Desktop approval alerts are ON (fires when tab is unfocused). Click to disable.';
      return;
    }
    dom.btnNotify.textContent = 'Alerts: OFF';
    dom.btnNotify.className = 'btn';
    dom.btnNotify.disabled = false;
    dom.btnNotify.setAttribute('aria-pressed', 'false');
    dom.btnNotify.title = perm === 'granted'
      ? 'Desktop approval alerts are OFF. Click to enable.'
      : 'Click to enable Desktop approval alerts';
  }

  function setNotifyEnabled(enabled) {
    ui.notificationsEnabled = Boolean(enabled);
    try { localStorage.setItem('haspra_notify_enabled', ui.notificationsEnabled ? 'true' : 'false'); } catch (_) { /* ignore */ }
    renderNotifyButton();
  }

  function closeApprovalNotification(id) {
    if (!id) return;
    const existing = ui.activeNotifications.get(id);
    if (existing) {
      ui.activeNotifications.delete(id);
      try { existing.close(); } catch (_) { /* ignore */ }
    }
  }

  function closeAllNotifications() {
    for (const [id, notif] of ui.activeNotifications.entries()) {
      ui.activeNotifications.delete(id);
      try { notif.close(); } catch (_) { /* ignore */ }
    }
  }

  function syncNotificationsWithSnapshot(pendingList) {
    const list = Array.isArray(pendingList) ? pendingList : [];
    const currentIds = new Set();
    for (const item of list) {
      if (item && item.id) {
        currentIds.add(item.id);
        ui.notifiedApprovalIds.add(item.id);
      }
    }
    for (const [id, notif] of ui.activeNotifications.entries()) {
      if (!currentIds.has(id)) {
        ui.activeNotifications.delete(id);
        try { notif.close(); } catch (_) { /* ignore */ }
      }
    }
    for (const id of Array.from(ui.notifiedApprovalIds)) {
      if (!currentIds.has(id)) {
        ui.notifiedApprovalIds.delete(id);
      }
    }
  }

  function notifyPendingApproval(item) {
    if (!item || !item.id) return;
    if (typeof Notification === 'undefined') return;
    if (Notification.permission !== 'granted' || !ui.notificationsEnabled) return;
    const isUnfocused = Boolean(document.hidden) || (typeof document.hasFocus === 'function' && !document.hasFocus());
    if (!isUnfocused) return;

    const title = 'Haspra Approval Required (' + (item.tool || 'tool') + ')';
    const body = buildApprovalNotificationBody(item);
    try {
      const notif = new Notification(title, {
        body,
        tag: 'haspra-approval-' + item.id,
        requireInteraction: true
      });
      ui.activeNotifications.set(item.id, notif);
      notif.onclick = () => {
        try { window.focus(); } catch (_) { /* ignore */ }
        ctx.switchTab('console');
        try { notif.close(); } catch (_) { /* ignore */ }
      };
      notif.onclose = () => {
        if (ui.activeNotifications.get(item.id) === notif) {
          ui.activeNotifications.delete(item.id);
        }
      };
    } catch (_) {
      /* ignore browser notification errors */
    }
  }

  function updateDocumentTitle() {
    const st = ui.state;
    const isPaused = Boolean(st && st.mode && st.mode.isPaused);
    const pendingCount = st && Array.isArray(st.pendingApprovals) ? st.pendingApprovals.length : 0;
    if (isPaused) {
      document.title = 'PAUSED \u2014 Haspra';
    } else if (pendingCount > 0) {
      document.title = '(' + pendingCount + ') Pending \u2014 Haspra';
    } else {
      document.title = 'Haspra \u2014 Local Workspace MCP Console';
    }
  }

  function bind() {
    ui.notificationsEnabled = readInitialNotifyEnabled();
    renderNotifyButton();

    if (dom.btnNotify) {
      dom.btnNotify.addEventListener('click', async () => {
        if (typeof Notification === 'undefined') return;
        if (Notification.permission === 'denied') {
          renderNotifyButton();
          toast('Browser blocked notifications \u2014 enable them for ' + getAdminHost() + ' in site settings', 'warn');
          return;
        }
        if (Notification.permission === 'granted') {
          const next = !ui.notificationsEnabled;
          setNotifyEnabled(next);
          toast(next ? 'Desktop approval alerts enabled' : 'Desktop approval alerts disabled', 'ok');
          return;
        }
        if (ui.busyActions.has('notify-perm')) return;
        ui.busyActions.add('notify-perm');
        try {
          const result = await Notification.requestPermission();
          if (result === 'granted') {
            setNotifyEnabled(true);
            toast('Desktop approval alerts enabled', 'ok');
          } else {
            setNotifyEnabled(false);
            toast('Desktop notifications blocked by browser', 'warn');
          }
        } catch (_) {
          setNotifyEnabled(false);
          toast('Desktop notifications blocked by browser', 'warn');
        } finally {
          ui.busyActions.delete('notify-perm');
        }
      });
    }
  }

  return {
    renderNotifyButton,
    setNotifyEnabled,
    closeApprovalNotification,
    closeAllNotifications,
    syncNotificationsWithSnapshot,
    notifyPendingApproval,
    updateDocumentTitle,
    bind
  };
}
