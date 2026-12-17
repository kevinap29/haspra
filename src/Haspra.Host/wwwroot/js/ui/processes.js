import { el, svgIcon, formatElapsed } from '../utils.js';

export function createProcessesController(ctx) {
  const { ui, dom, toast } = ctx;

  async function handleKillProcess(pid) {
    try {
      await ctx.client.killProcess(pid);
      toast('Process PID ' + pid + ' killed', 'warn');
    } catch (err) {
      toast((err && err.message) || 'Failed to kill process', 'error');
    }
  }

  function renderActiveProcesses() {
    const st = ui.state;
    if (!st) return;
    const procs = Array.isArray(st.activeProcesses) ? st.activeProcesses : [];
    if (procs.length === 0) {
      dom.activeProcsPanel.replaceChildren(
        el('div', { className: 'proc-idle' }, [
          el('span', { textContent: 'Active Processes (0) \u2014 Idle' }),
          el('span', { className: 'mono hint-text', textContent: (st.host && st.host.processGuardKind) || '-' })
        ])
      );
      return;
    }

    const cards = procs.map((p) => {
      const elapsedMs = Date.now() - new Date(p.startedUtc).getTime();
      return el('div', { className: 'proc-card', 'data-proc-pid': p.pid }, [
        el('div', { style: 'display:flex;align-items:center;justify-content:space-between;gap:8px;' }, [
          el('div', { style: 'display:flex;align-items:center;gap:8px;min-width:0;' }, [
            el('span', { className: 'spinner' }),
            el('span', { className: 'badge badge-teal mono', textContent: p.workspace }),
            el('span', { className: 'mono truncate', textContent: p.commandSummary })
          ]),
          el('button', {
            type: 'button',
            className: 'btn btn-xs btn-rose',
            'aria-label': 'Force-Stop process ' + p.pid,
            onClick: () => handleKillProcess(p.pid)
          }, [svgIcon('stop', 12), el('span', { textContent: 'Force-Stop' })])
        ]),
        el('div', { className: 'mono hint-text', style: 'display:flex;gap:10px;' }, [
          el('span', { textContent: 'PID ' + p.pid }),
          el('span', { textContent: '\u00B7 ' + p.processGuard }),
          el('span', { 'data-proc-timer': p.pid, textContent: '\u00B7 ' + formatElapsed(elapsedMs) })
        ]),
        el('div', { className: 'proc-tail', textContent: (p.tailLines || []).join('\n') })
      ]);
    });
    dom.activeProcsPanel.replaceChildren(...cards);
  }

  return {
    renderActiveProcesses,
    handleKillProcess
  };
}
