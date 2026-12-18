import { el } from '../utils.js';

export function createSessionDrawerController(ctx) {
  const { ui, dom, toast } = ctx;

  function renderSessionDrawer() {
    const st = ui.state;
    if (!st) return;
    const rules = Array.isArray(st.sessionRules) ? st.sessionRules : [];
    dom.sessionRulesEmpty.hidden = rules.length > 0;
    const rows = rules.map((rule) => el('div', {
      className: 'card',
      style: 'padding:10px 12px;display:flex;align-items:flex-start;justify-content:space-between;gap:8px;'
    }, [
      el('div', { style: 'display:flex;flex-direction:column;gap:4px;min-width:0;' }, [
        el('div', { style: 'display:flex;align-items:center;gap:6px;flex-wrap:wrap;' }, [
          el('span', { className: 'badge badge-teal mono', textContent: rule.tool }),
          el('span', { className: 'pill mono', textContent: rule.workspace }),
          el('span', { className: 'badge badge-neutral tabular', textContent: 'Hit: ' + rule.hitCount + 'x' })
        ]),
        el('div', { className: 'mono break-all', style: 'font-size:12px;', textContent: rule.pattern }),
        el('div', { className: 'hint-text', textContent: rule.label })
      ]),
      el('button', {
        type: 'button',
        className: 'btn btn-xs btn-icon',
        'aria-label': 'Delete session rule ' + rule.pattern,
        textContent: '\u00D7',
        onClick: async () => {
          try {
            await ctx.client.deleteSessionRule(rule.id);
            if (ui.state && Array.isArray(ui.state.sessionRules)) {
              ui.state.sessionRules = ui.state.sessionRules.filter((r) => r.id !== rule.id);
            }
            ctx.renderHeaderAndBanners();
            renderSessionDrawer();
            toast('Session rule removed', 'ok');
          } catch (err) {
            toast((err && err.message) || 'Failed to remove session rule', 'error');
          }
        }
      })
    ]));
    dom.sessionRulesList.replaceChildren(...rows);
  }

  function getFocusableElements(container) {
    if (!container) return [];
    const nodes = container.querySelectorAll(
      'button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'
    );
    return Array.from(nodes).filter((node) => !node.hidden && !node.closest('[hidden]'));
  }

  function openDrawer() {
    dom.drawerBackdrop.hidden = false;
    renderSessionDrawer();
    const closeBtn = dom.btnCloseDrawer || document.getElementById('btn-close-drawer');
    if (closeBtn && typeof closeBtn.focus === 'function') {
      closeBtn.focus();
    }
  }

  function closeDrawer() {
    if (dom.drawerBackdrop.hidden) return;
    dom.drawerBackdrop.hidden = true;
    if (dom.btnSessionRules && typeof dom.btnSessionRules.focus === 'function') {
      dom.btnSessionRules.focus();
    }
  }

  function bind() {
    dom.btnSessionRules.addEventListener('click', openDrawer);
    const closeBtn = dom.btnCloseDrawer || document.getElementById('btn-close-drawer');
    if (closeBtn) closeBtn.addEventListener('click', closeDrawer);
    dom.drawerBackdrop.addEventListener('click', (e) => {
      if (e.target === dom.drawerBackdrop) closeDrawer();
    });
    document.addEventListener('keydown', (e) => {
      if (dom.drawerBackdrop.hidden || e.key !== 'Tab') return;
      const drawer = dom.drawerPanel || document.getElementById('session-drawer');
      const focusables = getFocusableElements(drawer);
      if (focusables.length === 0) {
        e.preventDefault();
        return;
      }
      const first = focusables[0];
      const last = focusables[focusables.length - 1];
      if (e.shiftKey) {
        if (document.activeElement === first || !drawer.contains(document.activeElement)) {
          e.preventDefault();
          last.focus();
        }
      } else if (document.activeElement === last || !drawer.contains(document.activeElement)) {
        e.preventDefault();
        first.focus();
      }
    });
    document.getElementById('btn-reset-session-rules').addEventListener('click', async () => {
      try {
        await ctx.client.resetSessionRules();
        if (ui.state) ui.state.sessionRules = [];
        ctx.renderHeaderAndBanners();
        renderSessionDrawer();
        toast('All session rules cleared', 'warn');
      } catch (err) {
        toast((err && err.message) || 'Failed to clear session rules', 'error');
      }
    });
  }

  return {
    renderSessionDrawer,
    openDrawer,
    closeDrawer,
    bind
  };
}
