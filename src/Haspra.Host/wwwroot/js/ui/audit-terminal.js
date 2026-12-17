import { el, formatTimeShort } from '../utils.js';

function decisionBadgeClass(decision) {
  switch (decision) {
    case 'ALLOWED': return 'badge-sky';
    case 'APPROVED': return 'badge-emerald';
    case 'SESSION': return 'badge-teal';
    case 'AUTO': return 'badge-amber';
    case 'REJECTED': return 'badge-rose';
    case 'BLOCKED': return 'badge-rose-solid';
    default: return 'badge-neutral';
  }
}

export function createAuditTerminalController(ctx) {
  const { ui, dom, toast } = ctx;

  function renderAuditFilterPills() {
    const statuses = [
      { id: 'ALL', label: 'All' },
      { id: 'ALLOWED', label: 'Allowed' },
      { id: 'APPROVED', label: 'Approved' },
      { id: 'SESSION', label: 'Session' },
      { id: 'AUTO', label: 'Auto' },
      { id: 'REJECTED', label: 'Rejected' },
      { id: 'BLOCKED', label: 'Blocked' }
    ];
    const buttons = statuses.map((s) => el('button', {
      type: 'button',
      className: 'filter-pill' + (ui.auditFilter === s.id ? ' active' : ''),
      textContent: s.label,
      onClick: () => { ui.auditFilter = s.id; renderAuditFilterPills(); renderAuditLogs(); }
    }));
    dom.auditFilterPills.replaceChildren(...buttons);
  }

  function renderAuditLogs() {
    const st = ui.state;
    if (!st) return;
    const logs = Array.isArray(st.auditLogs) ? st.auditLogs : [];
    const q = ui.auditSearch.trim().toLowerCase();
    const filtered = logs.filter((entry) => {
      if (ui.auditClearedAtMs && new Date(entry.timestampUtc).getTime() <= ui.auditClearedAtMs) return false;
      if (ui.auditFilter !== 'ALL' && entry.decision !== ui.auditFilter) return false;
      if (!q) return true;
      const hay = [
        entry.tool, entry.workspace, entry.decision, entry.errorCode || '',
        entry.summary, entry.details && entry.details.decisionReason ? entry.details.decisionReason : ''
      ].join(' ').toLowerCase();
      return hay.includes(q);
    });

    dom.auditEmpty.hidden = filtered.length > 0;
    const nodes = filtered.map((entry) => {
      const isExpanded = ui.expandedAuditIds.has(entry.id);
      const mainBtn = el('button', {
        type: 'button',
        className: 'audit-row-main',
        'aria-expanded': String(isExpanded),
        onClick: () => {
          if (ui.expandedAuditIds.has(entry.id)) ui.expandedAuditIds.delete(entry.id);
          else ui.expandedAuditIds.add(entry.id);
          renderAuditLogs();
        }
      }, [
        el('span', { style: 'color:#71717a;', textContent: formatTimeShort(entry.timestampUtc) }),
        el('span', { className: 'badge ' + decisionBadgeClass(entry.decision), textContent: entry.decision }),
        el('span', { style: 'color:#2dd4bf;', className: 'truncate', textContent: '[' + entry.workspace + ']' }),
        el('span', { className: 'audit-tool-col truncate', style: 'color:#a1a1aa;', textContent: entry.tool }),
        el('span', { className: 'truncate', textContent: entry.summary }),
        el('span', { style: 'color:#71717a;text-align:right;', textContent: entry.durationMs + 'ms' })
      ]);

      const children = [mainBtn];
      if (isExpanded) {
        const det = entry.details;
        const payload = {
          requestId: entry.requestId,
          gate: entry.gate,
          errorCode: entry.errorCode,
          decisionReason: det ? det.decisionReason : null,
          touchedFiles: det && det.touchedFiles ? det.touchedFiles : undefined,
          command: det && det.command ? det.command : undefined,
          outputCap: det && det.outputBytes != null
            ? (det.outputCapBytes != null
              ? det.outputBytes + ' B / ' + det.outputCapBytes + ' B cap'
              : det.outputBytes + ' B')
            : undefined,
          spillId: det && det.spillId ? det.spillId : undefined,
          rejectReason: det && det.rejectReason ? det.rejectReason : undefined
        };
        children.push(el('div', {
          className: 'audit-detail',
          textContent: JSON.stringify(payload, null, 2)
        }));
      }
      return el('div', { className: 'audit-row' }, children);
    });

    dom.auditList.replaceChildren(...nodes);
    if (ui.auditAutoScroll) dom.auditList.scrollTop = 0;
  }

  function bind() {
    dom.auditSearch.addEventListener('input', (e) => {
      ui.auditSearch = e.target.value;
      renderAuditLogs();
    });
    dom.btnAuditAutoscroll.addEventListener('click', () => {
      ui.auditAutoScroll = !ui.auditAutoScroll;
      dom.btnAuditAutoscroll.textContent = 'Auto-Scroll: ' + (ui.auditAutoScroll ? 'ON' : 'OFF');
      dom.btnAuditAutoscroll.className = 'btn btn-xs' + (ui.auditAutoScroll ? ' btn-teal' : '');
      dom.btnAuditAutoscroll.setAttribute('aria-pressed', String(ui.auditAutoScroll));
    });
    dom.auditList.addEventListener('scroll', () => {
      if (dom.auditList.scrollTop > 24 && ui.auditAutoScroll) {
        ui.auditAutoScroll = false;
        dom.btnAuditAutoscroll.textContent = 'Auto-Scroll: OFF';
        dom.btnAuditAutoscroll.className = 'btn btn-xs';
        dom.btnAuditAutoscroll.setAttribute('aria-pressed', 'false');
      }
    });
    dom.btnAuditExport.addEventListener('click', async () => {
      try {
        await ctx.client.exportAuditJsonl();
        toast('Exported audit log (.jsonl)', 'ok');
      } catch (err) {
        toast((err && err.message) || 'Failed to export audit log', 'error');
      }
    });
    dom.btnAuditClear.addEventListener('click', () => {
      ui.auditClearedAtMs = Date.now();
      renderAuditLogs();
      toast('Audit terminal view cleared (server history preserved)', 'ok');
    });
  }

  return {
    renderAuditFilterPills,
    renderAuditLogs,
    bind
  };
}
