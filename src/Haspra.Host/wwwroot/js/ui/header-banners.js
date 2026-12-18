import { el } from '../utils.js';

export function createHeaderBannersController(ctx) {
  const { ui, dom, toast } = ctx;

  function showCsrfExpiredBanner(message) {
    dom.bannerCsrfMsg.replaceChildren(
      el('strong', { textContent: 'ADMIN SESSION EXPIRED (CSRF_INVALID): ' }),
      document.createTextNode(
        message || 'Haspra restarted or CSRF nonce is invalid \u2014 reload the page to renew your admin session.'
      )
    );
    dom.bannerCsrf.hidden = false;
  }

  function switchTab(tab) {
    ui.activeTab = tab;
    const isConsole = tab === 'console';
    dom.tabBtnConsole.setAttribute('aria-selected', String(isConsole));
    dom.tabBtnWorkspaces.setAttribute('aria-selected', String(!isConsole));
    dom.panelConsole.hidden = !isConsole;
    dom.panelWorkspaces.hidden = isConsole;
  }

  function renderHeaderAndBanners() {
    const st = ui.state;
    if (!st) return;

    const host = st.host || {};
    const mode = st.mode || { autoApproveMode: 'off', isPaused: false, loopBreaker: null };
    const pendingApprovals = Array.isArray(st.pendingApprovals) ? st.pendingApprovals : [];
    const activeProcesses = Array.isArray(st.activeProcesses) ? st.activeProcesses : [];
    const sessionRules = Array.isArray(st.sessionRules) ? st.sessionRules : [];
    const workspaces = Array.isArray(st.workspaces) ? st.workspaces : [];
    const auditLogs = Array.isArray(st.auditLogs) ? st.auditLogs : [];

    dom.hdrOsPill.textContent = (host.version || '-') + ' \u00B7 ' + (host.osRid || '-');

    const mcpPort = host.mcpPort != null ? host.mcpPort : 5100;
    const pendingCount = pendingApprovals.length;
    const procCount = activeProcesses.length;
    if (mode.isPaused) {
      dom.hdrMcpDot.className = 'dot dot-rose';
      dom.hdrMcpText.textContent = 'MCP :' + mcpPort + ' \u2022 PAUSED';
    } else if (procCount > 0) {
      dom.hdrMcpDot.className = 'dot dot-teal';
      dom.hdrMcpText.textContent = 'MCP :' + mcpPort + ' \u2022 Executing (' + procCount + ')';
    } else if (pendingCount > 0) {
      dom.hdrMcpDot.className = 'dot dot-amber';
      dom.hdrMcpText.textContent = 'MCP :' + mcpPort + ' \u2022 ' + pendingCount + ' Pending';
    } else {
      dom.hdrMcpDot.className = 'dot dot-emerald';
      dom.hdrMcpText.textContent = 'MCP :' + mcpPort + ' \u2022 Ready';
    }

    dom.autoOff.className = 'seg-btn' + (mode.autoApproveMode === 'off' ? ' active-off' : '');
    dom.autoSafe.className = 'seg-btn' + (mode.autoApproveMode === 'safe' ? ' active-safe' : '');
    dom.autoFull.className = 'seg-btn' + (mode.autoApproveMode === 'full' ? ' active-full' : '');

    dom.sessionRulesCount.textContent = String(sessionRules.length);

    if (mode.isPaused) {
      dom.btnPause.className = 'btn btn-paused-active';
      dom.btnPause.textContent = 'PAUSED \u2014 Click to Resume';
    } else {
      dom.btnPause.className = 'btn btn-rose-outline';
      dom.btnPause.textContent = 'Pause All Calls';
    }

    const showAuto = mode.autoApproveMode !== 'off';
    dom.bannerAuto.hidden = !showAuto;
    if (showAuto) {
      const label = mode.autoApproveMode === 'full' ? 'Full' : 'Safe';
      dom.bannerAutoLabel.textContent = 'AUTO-APPROVE ACTIVE (' + label + ' \u00B7 Global)';
      const lb = mode.loopBreaker || {
        mutationsInWindow: 0,
        maxMutationsPerMinute: 10,
        consecutiveFailures: 0,
        maxConsecutiveFailures: 3
      };
      dom.bannerLbCounters.textContent =
        'Mutations: ' + lb.mutationsInWindow + '/' + lb.maxMutationsPerMinute +
        ' per 60s \u00B7 Consecutive Failures: ' + lb.consecutiveFailures + '/' + lb.maxConsecutiveFailures;
    }

    dom.bannerPaused.hidden = !mode.isPaused;

    const lbTriggered = Boolean(mode.loopBreaker && mode.loopBreaker.triggered);
    dom.bannerLb.hidden = !lbTriggered;
    if (lbTriggered) {
      dom.bannerLbReason.textContent = mode.loopBreaker.reason || 'LOOP BREAKER TRIGGERED: Auto-Approve automatically reset to OFF.';
    }

    dom.navPendingBadge.hidden = pendingCount === 0;
    dom.navPendingBadge.textContent = String(pendingCount);
    dom.navProcDot.hidden = procCount === 0;
    const enabledWs = workspaces.filter((w) => w.enabled).length;
    dom.navWsBadge.textContent = enabledWs + ' active';

    const adminPort = host.adminPort != null ? host.adminPort : 5101;
    if (dom.statusAdminPort) {
      dom.statusAdminPort.textContent = 'Admin :' + adminPort + ' (Localhost-Only \u00B7 CSRF Protected)';
    }
    dom.statusGuardrail.textContent = 'Guardrail: sdlc-guardrails.mjs (' + (host.sdlcGuardrailStatus || 'Unknown') + ')';
    dom.statusWsCount.textContent = enabledWs === 1 ? '1 Workspace Enabled' : enabledWs + ' Workspaces Enabled';
    dom.statusAuditCount.textContent = auditLogs.length + ' Audit Events';
    dom.statusActiveProc.hidden = procCount === 0;
    dom.statusActiveProc.textContent = 'Running CLI: ' + procCount;
    ctx.updateDocumentTitle();
    ctx.renderNotifyButton();
  }

  async function handleSetAutoApprove(mode) {
    try {
      const res = await ctx.client.setAutoApprove({ mode });
      if (res && ui.state) {
        ui.state.mode = res;
        renderHeaderAndBanners();
      }
      toast('Auto-Approve set to ' + mode.toUpperCase(), mode === 'off' ? 'ok' : 'warn');
    } catch (err) {
      toast((err && err.message) || 'Failed to change Auto-Approve mode', 'error');
    }
  }

  async function handleTogglePause(forceValue) {
    if (!ui.state || !ui.state.mode) return;
    const next = forceValue !== undefined ? forceValue : !ui.state.mode.isPaused;
    try {
      await ctx.client.setPaused(next);
      ui.state.mode.isPaused = next;
      renderHeaderAndBanners();
      toast(next ? 'All MCP calls PAUSED' : 'MCP calls resumed', next ? 'warn' : 'ok');
    } catch (err) {
      toast((err && err.message) || 'Failed to toggle pause', 'error');
    }
  }

  function bind() {
    dom.tabBtnConsole.addEventListener('click', () => switchTab('console'));
    dom.tabBtnWorkspaces.addEventListener('click', () => switchTab('workspaces'));

    dom.autoOff.addEventListener('click', () => handleSetAutoApprove('off'));
    dom.autoSafe.addEventListener('click', () => handleSetAutoApprove('safe'));
    dom.autoFull.addEventListener('click', () => handleSetAutoApprove('full'));
    dom.btnBannerAutoOff.addEventListener('click', () => handleSetAutoApprove('off'));
    dom.btnPause.addEventListener('click', () => handleTogglePause());
    dom.btnBannerResume.addEventListener('click', () => handleTogglePause(false));
    dom.btnBannerLbDismiss.addEventListener('click', async () => {
      try {
        const res = await ctx.client.dismissLoopBreaker();
        if (res && ui.state) {
          ui.state.mode = res;
          renderHeaderAndBanners();
        }
        toast('Loop Breaker alert dismissed', 'ok');
      } catch (err) {
        toast((err && err.message) || 'Failed to dismiss Loop Breaker alert', 'error');
      }
    });
    dom.btnBannerCsrfReload.addEventListener('click', () => window.location.reload());

    dom.btnSync.addEventListener('click', async () => {
      if (ui.busyActions.has('sync')) return;
      ui.busyActions.add('sync');
      dom.btnSync.disabled = true;
      dom.approvalsSkeleton.hidden = false;
      dom.workspacesSkeleton.hidden = false;
      try {
        ui.state = await ctx.client.getState();
        ctx.syncNotificationsWithSnapshot(ui.state && ui.state.pendingApprovals);
        ctx.renderAll();
        if (ctx.ensureStreamConnected) ctx.ensureStreamConnected();
        toast('State synchronized', 'ok');
      } catch (err) {
        toast((err && err.message) || 'Failed to synchronize state', 'error');
      } finally {
        dom.approvalsSkeleton.hidden = true;
        dom.workspacesSkeleton.hidden = true;
        dom.btnSync.disabled = false;
        ui.busyActions.delete('sync');
      }
    });
  }

  return {
    showCsrfExpiredBanner,
    switchTab,
    renderHeaderAndBanners,
    handleSetAutoApprove,
    handleTogglePause,
    bind
  };
}
