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

  function bind() {
    dom.btnSessionRules.addEventListener('click', () => {
      dom.drawerBackdrop.hidden = false;
      renderSessionDrawer();
    });
    document.getElementById('btn-close-drawer').addEventListener('click', () => { dom.drawerBackdrop.hidden = true; });
    dom.drawerBackdrop.addEventListener('click', (e) => {
      if (e.target === dom.drawerBackdrop) dom.drawerBackdrop.hidden = true;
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
    bind
  };
}
