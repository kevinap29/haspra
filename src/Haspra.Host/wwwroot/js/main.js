import { LiveHaspraClient } from './api-client.js';
import {
  isValidAlias,
  validateRootPath,
  canApproveForSession,
  formatDiffLineText,
  buildApprovalNotificationBody,
  formatCountdown,
  formatElapsed,
  formatHeartbeatText,
  getOAuthStatus,
  createToast,
  createCopyText,
  initTheme
} from './utils.js';
import { createNotificationController } from './notifications.js';
import { createHeaderBannersController } from './ui/header-banners.js';
import { createApprovalsController } from './ui/approvals.js';
import { createProcessesController } from './ui/processes.js';
import { createAuditTerminalController } from './ui/audit-terminal.js';
import { createWorkspacesController } from './ui/workspaces.js';
import { createCredentialsController } from './ui/credentials.js';
import { createSessionDrawerController } from './ui/session-drawer.js';

function escapeAttrValue(value) {
  const str = String(value);
  if (typeof CSS !== 'undefined' && typeof CSS.escape === 'function') {
    return CSS.escape(str);
  }
  return str.replace(/\\/g, '\\\\').replace(/"/g, '\\"');
}

function queryDom() {
  return {
    hdrOsPill: document.getElementById('hdr-os-pill'),
    hdrMcpPill: document.getElementById('hdr-mcp-pill'),
    hdrMcpDot: document.getElementById('hdr-mcp-dot'),
    hdrMcpText: document.getElementById('hdr-mcp-text'),
    autoOff: document.getElementById('auto-off'),
    autoSafe: document.getElementById('auto-safe'),
    autoFull: document.getElementById('auto-full'),
    btnSessionRules: document.getElementById('btn-session-rules'),
    sessionRulesCount: document.getElementById('session-rules-count'),
    btnPause: document.getElementById('btn-pause'),
    btnNotify: document.getElementById('btn-notify'),
    btnTheme: document.getElementById('btn-theme'),
    iconSun: document.getElementById('icon-sun'),
    iconMoon: document.getElementById('icon-moon'),
    bannerAuto: document.getElementById('banner-auto-approve'),
    bannerAutoLabel: document.getElementById('banner-auto-label'),
    bannerLbCounters: document.getElementById('banner-lb-counters'),
    btnBannerAutoOff: document.getElementById('btn-banner-auto-off'),
    bannerPaused: document.getElementById('banner-paused'),
    btnBannerResume: document.getElementById('btn-banner-resume'),
    bannerLb: document.getElementById('banner-loop-breaker'),
    bannerLbReason: document.getElementById('banner-lb-reason'),
    btnBannerLbDismiss: document.getElementById('btn-banner-lb-dismiss'),
    bannerCsrf: document.getElementById('banner-csrf-expired'),
    bannerCsrfMsg: document.getElementById('banner-csrf-msg'),
    btnBannerCsrfReload: document.getElementById('btn-banner-csrf-reload'),
    tabBtnConsole: document.getElementById('tab-btn-console'),
    tabBtnWorkspaces: document.getElementById('tab-btn-workspaces'),
    navPendingBadge: document.getElementById('nav-pending-badge'),
    navProcDot: document.getElementById('nav-proc-dot'),
    navWsBadge: document.getElementById('nav-ws-badge'),
    btnSync: document.getElementById('btn-sync'),
    panelConsole: document.getElementById('panel-console'),
    panelWorkspaces: document.getElementById('panel-workspaces'),
    approvalsList: document.getElementById('approvals-list'),
    approvalsEmpty: document.getElementById('approvals-empty'),
    approvalsSkeleton: document.getElementById('approvals-skeleton'),
    queueCountBadge: document.getElementById('queue-count-badge'),
    activeProcsPanel: document.getElementById('active-processes-panel'),
    auditSearch: document.getElementById('audit-search'),
    auditFilterPills: document.getElementById('audit-filter-pills'),
    btnAuditAutoscroll: document.getElementById('btn-audit-autoscroll'),
    btnAuditExport: document.getElementById('btn-audit-export'),
    btnAuditClear: document.getElementById('btn-audit-clear'),
    auditList: document.getElementById('audit-log-list'),
    auditEmpty: document.getElementById('audit-empty'),
    btnAddWorkspace: document.getElementById('btn-add-workspace'),
    workspacesGrid: document.getElementById('workspaces-grid'),
    workspacesSkeleton: document.getElementById('workspaces-skeleton'),
    guardrailDenylist: document.getElementById('guardrail-denylist-chips'),
    guardrailSdlcStatus: document.getElementById('guardrail-sdlc-status'),
    btnConfigureSdlc: document.getElementById('btn-configure-sdlc'),
    guardrailAllowedHosts: document.getElementById('guardrail-allowed-hosts'),
    oauthMcpUrl: document.getElementById('oauth-mcp-url'),
    oauthClientId: document.getElementById('oauth-client-id'),
    oauthSecretFp: document.getElementById('oauth-secret-fp'),
    oauthTokenPolicy: document.getElementById('oauth-token-policy'),
    oauthSessionsBadge: document.getElementById('oauth-sessions-badge'),
    oauthGraceBox: document.getElementById('oauth-grace-box'),
    oauthGraceTimer: document.getElementById('oauth-grace-timer'),
    tokenFp: document.getElementById('token-fp'),
    tokenStorage: document.getElementById('token-storage'),
    tokenCreated: document.getElementById('token-created'),
    tokenLastUsed: document.getElementById('token-last-used'),
    tokenGraceBox: document.getElementById('token-grace-box'),
    tokenGraceTimer: document.getElementById('token-grace-timer'),
    statusAdminPort: document.getElementById('status-admin-port'),
    statusGuardrail: document.getElementById('status-guardrail'),
    statusWsCount: document.getElementById('status-ws-count'),
    statusAuditCount: document.getElementById('status-audit-count'),
    statusActiveProc: document.getElementById('status-active-proc'),
    statusSse: document.getElementById('status-sse'),
    dlgWorkspace: document.getElementById('dlg-workspace'),
    wsForm: document.getElementById('ws-form'),
    wsDlgTitle: document.getElementById('ws-dlg-title'),
    wsAlias: document.getElementById('ws-alias'),
    wsRootPath: document.getElementById('ws-root-path'),
    wsPolicy: document.getElementById('ws-policy'),
    wsAutoOverride: document.getElementById('ws-auto-override'),
    wsBranches: document.getElementById('ws-branches'),
    wsEnabled: document.getElementById('ws-enabled'),
    wsFormError: document.getElementById('ws-form-error'),
    dlgSdlcBundle: document.getElementById('dlg-sdlc-bundle'),
    sdlcForm: document.getElementById('sdlc-form'),
    sdlcBundlePath: document.getElementById('sdlc-bundle-path'),
    sdlcFormError: document.getElementById('sdlc-form-error'),
    sdlcPreviewBox: document.getElementById('sdlc-preview-box'),
    btnSdlcTest: document.getElementById('btn-sdlc-test'),
    btnSdlcSave: document.getElementById('btn-sdlc-save'),
    dlgRevokeConfirm: document.getElementById('dlg-revoke-confirm'),
    revokeDlgTitle: document.getElementById('revoke-dlg-title'),
    revokeDlgDesc: document.getElementById('revoke-dlg-desc'),
    dlgOAuthReveal: document.getElementById('dlg-oauth-reveal'),
    revealOAuthUrl: document.getElementById('reveal-oauth-url'),
    revealOAuthClientId: document.getElementById('reveal-oauth-client-id'),
    revealOAuthSecret: document.getElementById('reveal-oauth-secret'),
    oauthRevealAck: document.getElementById('oauth-reveal-ack'),
    btnOAuthRevealClose: document.getElementById('btn-oauth-reveal-close'),
    dlgTokenReveal: document.getElementById('dlg-token-reveal'),
    revealTokenValue: document.getElementById('reveal-token-value'),
    revealTokenHeader: document.getElementById('reveal-token-header'),
    tokenRevealAck: document.getElementById('token-reveal-ack'),
    btnTokenRevealClose: document.getElementById('btn-token-reveal-close'),
    btnCopyGeminiSkill: document.getElementById('btn-copy-gemini-skill'),
    btnPreviewGeminiSkill: document.getElementById('btn-preview-gemini-skill'),
    dlgGeminiSkill: document.getElementById('dlg-gemini-skill'),
    geminiSkillName: document.getElementById('gemini-skill-name'),
    geminiSkillMarkdown: document.getElementById('gemini-skill-markdown'),
    btnCopyGeminiSkillModal: document.getElementById('btn-copy-gemini-skill-modal'),
    btnGeminiSkillClose: document.getElementById('btn-gemini-skill-close'),
    btnGeminiSkillCloseX: document.getElementById('btn-gemini-skill-close-x'),
    drawerBackdrop: document.getElementById('session-drawer-backdrop'),
    drawerPanel: document.getElementById('session-drawer'),
    btnCloseDrawer: document.getElementById('btn-close-drawer'),
    sessionRulesList: document.getElementById('session-rules-list'),
    sessionRulesEmpty: document.getElementById('session-rules-empty'),
    toastStack: document.getElementById('toast-stack')
  };
}

function initApp() {
  const csrfMeta = document.querySelector('meta[name="haspra-csrf"]');
  const csrfToken = csrfMeta ? csrfMeta.getAttribute('content') : '';

  const ui = {
    activeTab: 'console',
    activeFileIndexByApproval: new Map(),
    approvalDrafts: new Map(),
    expandedAuditIds: new Set(),
    auditSearch: '',
    auditFilter: 'ALL',
    auditAutoScroll: true,
    auditClearedAtMs: 0,
    editingWorkspaceAlias: null,
    confirmRemoveAlias: null,
    pendingRevokeAction: null,
    busyActions: new Set(),
    notificationsEnabled: false,
    notifiedApprovalIds: new Set(),
    activeNotifications: new Map(),
    state: null
  };

  const dom = queryDom();
  const toast = createToast(dom);
  const copyText = createCopyText(toast);

  const ctx = {
    ui,
    dom,
    toast,
    copyText,
    client: null,
    switchTab: null,
    renderHeaderAndBanners: null,
    renderAll: null,
    updateDocumentTitle: null,
    renderNotifyButton: null,
    syncNotificationsWithSnapshot: null,
    ensureStreamConnected: null
  };

  const headerBanners = createHeaderBannersController(ctx);
  const notifications = createNotificationController(ctx);
  const approvals = createApprovalsController(ctx);
  const processes = createProcessesController(ctx);
  const auditTerminal = createAuditTerminalController(ctx);
  const workspaces = createWorkspacesController(ctx);
  const credentials = createCredentialsController(ctx);
  const sessionDrawer = createSessionDrawerController(ctx);

  ctx.client = new LiveHaspraClient(csrfToken, {
    onCsrfInvalid: headerBanners.showCsrfExpiredBanner
  });
  ctx.switchTab = headerBanners.switchTab;
  ctx.renderHeaderAndBanners = headerBanners.renderHeaderAndBanners;
  ctx.updateDocumentTitle = notifications.updateDocumentTitle;
  ctx.renderNotifyButton = notifications.renderNotifyButton;
  ctx.syncNotificationsWithSnapshot = notifications.syncNotificationsWithSnapshot;
  ctx.renderAll = () => {
    headerBanners.renderHeaderAndBanners();
    approvals.renderApprovals();
    processes.renderActiveProcesses();
    auditTerminal.renderAuditLogs();
    workspaces.renderWorkspaces();
    credentials.renderCredentials();
    sessionDrawer.renderSessionDrawer();
  };

  initTheme(dom);
  notifications.bind();
  headerBanners.bind();
  auditTerminal.bind();
  workspaces.bind();
  credentials.bind();
  sessionDrawer.bind();

  /* Keyboard Shortcuts (A / S / R + Escape) */
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && !dom.drawerBackdrop.hidden) {
      sessionDrawer.closeDrawer();
      return;
    }
    if (e.repeat) return;
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    const tag = document.activeElement ? document.activeElement.tagName : '';
    if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || (document.activeElement && document.activeElement.isContentEditable)) return;
    if (document.querySelector('dialog[open]')) return;
    if (!dom.drawerBackdrop.hidden) return;
    if (ui.activeTab !== 'console') return;
    if (!ui.state || !Array.isArray(ui.state.pendingApprovals) || ui.state.pendingApprovals.length === 0) return;

    const top = ui.state.pendingApprovals[0];
    const k = e.key.toUpperCase();
    if (k === 'A') {
      e.preventDefault();
      approvals.handleResolve(top.id, 'once', null, '');
    } else if (k === 'S' && canApproveForSession(top)) {
      e.preventDefault();
      const card = dom.approvalsList.querySelector('[data-approval-id="' + escapeAttrValue(top.id) + '"]');
      const sel = card ? card.querySelector('select') : null;
      approvals.handleResolve(top.id, 'session', sel ? sel.value : top.sessionScopeOptions[0].scope, '');
    } else if (k === 'R') {
      e.preventDefault();
      const card = dom.approvalsList.querySelector('[data-approval-id="' + escapeAttrValue(top.id) + '"]');
      const inp = card ? card.querySelector('input') : null;
      approvals.handleResolve(top.id, 'reject', null, inp ? inp.value : '');
    }
  });

  /* Lightweight Live UI Countdown / Process Timer Loop */
  const timerIntervalId = setInterval(() => {
    if (!ui.state) return;
    const now = Date.now();
    for (const item of (ui.state.pendingApprovals || [])) {
      const rem = Math.max(0, new Date(item.expiresUtc).getTime() - now);
      const sec = rem / 1000;
      const total = (item.timeoutSeconds || 75) * 1000;
      const pct = Math.max(0, Math.min(100, (rem / total) * 100));
      const txtEl = document.querySelector('[data-countdown-text="' + escapeAttrValue(item.id) + '"]');
      const barEl = document.querySelector('[data-countdown-bar="' + escapeAttrValue(item.id) + '"]');
      if (txtEl) {
        txtEl.textContent = sec < 10 ? formatCountdown(rem) + ' Auto-Rejecting...' : formatCountdown(rem);
        txtEl.classList.toggle('timer-critical', sec < 10);
      }
      if (barEl) {
        barEl.style.width = pct.toFixed(1) + '%';
        barEl.style.background = sec < 10 ? 'var(--rose-600)' : sec < 20 ? 'var(--amber-500)' : 'var(--teal-500)';
      }
    }
    for (const proc of (ui.state.activeProcesses || [])) {
      const tEl = document.querySelector('[data-proc-timer="' + escapeAttrValue(proc.pid) + '"]');
      if (tEl) tEl.textContent = '\u00B7 ' + formatElapsed(now - new Date(proc.startedUtc).getTime());
    }
    if (ui.state.tokenStatus && ui.state.tokenStatus.previousExpiresUtc) {
      const rem = Math.max(0, new Date(ui.state.tokenStatus.previousExpiresUtc).getTime() - now);
      dom.tokenGraceTimer.textContent = formatCountdown(rem);
      if (rem <= 0) dom.tokenGraceBox.hidden = true;
    }
    const oauthStatus = getOAuthStatus(ui.state.tokenStatus);
    if (oauthStatus && oauthStatus.previousClientSecretExpiresUtc) {
      const rem = Math.max(0, new Date(oauthStatus.previousClientSecretExpiresUtc).getTime() - now);
      dom.oauthGraceTimer.textContent = formatCountdown(rem);
      if (rem <= 0) dom.oauthGraceBox.hidden = true;
    }
  }, 250);

  /* Subscribe to Live SSE Stream */
  function setSseStatus(text, statusClass) {
    dom.statusSse.textContent = text;
    dom.statusSse.className = statusClass;
  }

  function handleSseEvent(eventType, payload) {
    if (eventType === '_stream_open') {
      setSseStatus('SSE Stream: Connected', 'status-ok');
      return;
    }
    if (eventType === '_stream_closed') {
      setSseStatus('SSE Stream: Disconnected \u2014 click Sync', 'status-err');
      return;
    }
    if (eventType === '_stream_error') {
      setSseStatus('SSE Stream: Reconnecting...', 'status-warn');
      return;
    }
    if (eventType === 'snapshot') {
      ui.state = payload;
      notifications.syncNotificationsWithSnapshot(payload && payload.pendingApprovals);
      dom.approvalsSkeleton.hidden = true;
      dom.workspacesSkeleton.hidden = true;
      setSseStatus('SSE Stream: Connected', 'status-ok');
      ctx.renderAll();
      return;
    }
    if (!ui.state) return;

    if (eventType === 'pending_approval') {
      if (!Array.isArray(ui.state.pendingApprovals)) ui.state.pendingApprovals = [];
      const idx = ui.state.pendingApprovals.findIndex((a) => a.id === payload.id);
      if (idx >= 0) ui.state.pendingApprovals[idx] = payload;
      else ui.state.pendingApprovals.push(payload);
      headerBanners.renderHeaderAndBanners();
      approvals.renderApprovals();
      if (payload && payload.id && !ui.notifiedApprovalIds.has(payload.id)) {
        ui.notifiedApprovalIds.add(payload.id);
        notifications.notifyPendingApproval(payload);
      }
    } else if (eventType === 'approval_heartbeat') {
      if (payload && payload.id) {
        const item = (ui.state.pendingApprovals || []).find((a) => a.id === payload.id);
        if (item) item.lastHeartbeatUtc = payload.lastHeartbeatUtc;
        const hbEl = document.querySelector('[data-heartbeat-text="' + escapeAttrValue(payload.id) + '"]');
        if (hbEl) hbEl.textContent = formatHeartbeatText(payload.lastHeartbeatUtc);
      }
    } else if (eventType === 'approval_resolved') {
      ui.state.pendingApprovals = (ui.state.pendingApprovals || []).filter((a) => a.id !== payload.id);
      ui.activeFileIndexByApproval.delete(payload.id);
      ui.approvalDrafts.delete(payload.id);
      if (payload && payload.id) {
        ui.notifiedApprovalIds.delete(payload.id);
        notifications.closeApprovalNotification(payload.id);
      }
      if (payload.decision === 'timeout') toast('Approval request timed out (Auto-Rejected)', 'warn');
      else if (payload.decision === 'cancelled') toast('Approval request cancelled (client disconnected)', 'warn');
      headerBanners.renderHeaderAndBanners();
      approvals.renderApprovals();
    } else if (eventType === 'process_state') {
      if (!Array.isArray(ui.state.activeProcesses)) ui.state.activeProcesses = [];
      if (payload.status === 'running') {
        const idx = ui.state.activeProcesses.findIndex((p) => p.pid === payload.pid);
        if (idx >= 0) ui.state.activeProcesses[idx] = payload;
        else ui.state.activeProcesses.push(payload);
      } else {
        ui.state.activeProcesses = ui.state.activeProcesses.filter((p) => p.pid !== payload.pid);
      }
      headerBanners.renderHeaderAndBanners();
      processes.renderActiveProcesses();
    } else if (eventType === 'audit_entry') {
      if (!Array.isArray(ui.state.auditLogs)) ui.state.auditLogs = [];
      ui.state.auditLogs.unshift(payload);
      if (ui.state.auditLogs.length > 200) ui.state.auditLogs.length = 200;
      headerBanners.renderHeaderAndBanners();
      auditTerminal.renderAuditLogs();
    } else if (eventType === 'mode_changed') {
      ui.state.mode = payload;
      headerBanners.renderHeaderAndBanners();
    } else if (eventType === 'session_rules_updated') {
      ui.state.sessionRules = Array.isArray(payload) ? payload : [];
      headerBanners.renderHeaderAndBanners();
      sessionDrawer.renderSessionDrawer();
    } else if (eventType === 'workspaces_updated') {
      ui.state.workspaces = Array.isArray(payload) ? payload : [];
      headerBanners.renderHeaderAndBanners();
      workspaces.renderWorkspaces();
    } else if (eventType === 'token_status_changed') {
      ui.state.tokenStatus = payload;
      credentials.renderCredentials();
    } else if (eventType === 'host_updated') {
      ui.state.host = payload;
      headerBanners.renderHeaderAndBanners();
      workspaces.renderWorkspaces();
      credentials.renderCredentials();
    }
  }

  auditTerminal.renderAuditFilterPills();
  let unsubscribeSse = ctx.client.subscribe(handleSseEvent);
  ctx.ensureStreamConnected = () => {
    const closedState = typeof EventSource !== 'undefined' && typeof EventSource.CLOSED === 'number'
      ? EventSource.CLOSED
      : 2;
    if (!ctx.client.eventSource || ctx.client.eventSource.readyState === closedState) {
      setSseStatus('SSE Stream: Connecting...', 'status-warn');
      unsubscribeSse = ctx.client.subscribe(handleSseEvent);
    }
  };

  window.addEventListener('beforeunload', () => {
    clearInterval(timerIntervalId);
    if (unsubscribeSse) unsubscribeSse();
    notifications.closeAllNotifications();
  });
}

if (typeof globalThis !== 'undefined') {
  globalThis.HaspraApp = {
    LiveHaspraClient,
    isValidAlias,
    validateRootPath,
    canApproveForSession,
    formatDiffLineText,
    buildApprovalNotificationBody
  };
}

if (typeof document !== 'undefined' && document.getElementById('app-shell')) {
  initApp();
}
